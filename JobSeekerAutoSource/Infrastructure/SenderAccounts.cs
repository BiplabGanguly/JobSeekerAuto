using System.ComponentModel.DataAnnotations; // Validate original setup inputs.
using JobSeekerAutoSource.Application; // Implement account settings and delivery contracts.
using JobSeekerAutoSource.Domain; // Store protected per-user credentials.
using Microsoft.AspNetCore.DataProtection; // Encrypt and authenticate stored app passwords.
using Microsoft.EntityFrameworkCore; // Owner-scoped SQL Server persistence.

namespace JobSeekerAutoSource.Infrastructure;

// The operator configures trusted server addresses; users never provide arbitrary network destinations.
public sealed class SmtpProfile
{
    public string Id { get; set; } = ""; // Stable selection key.
    public string Label { get; set; } = ""; // User-readable label.
    public string Host { get; set; } = ""; // Trusted STARTTLS server.
    public int Port { get; set; } = 587; // Explicit STARTTLS port.
    public bool AllowAnonymous { get; set; } // Only for a trusted relay or isolated test.
}

public sealed class SenderAccounts(IDbContextFactory<JobDbContext> factory, IDataProtectionProvider protection, IReadOnlyList<SmtpProfile> profiles) : ISenderAccounts
{
    public IReadOnlyList<TransportChoice> Choices => profiles.Select(p => new TransportChoice(p.Id, p.Label)).ToList(); // Never expose the stored secret.
    private IDataProtector Protector(string owner) => protection.CreateProtector("JobSeeker.SenderPassword.v1", owner); // Bind ciphertext to this user.

    public async Task<SenderSummary?> GetAsync(string userId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Short-lived context.
        return await db.SenderAccounts.AsNoTracking().Where(a => a.UserId == userId).Select(a => new SenderSummary(a.Address, a.TransportId, a.UpdatedUtc)).SingleOrDefaultAsync(ct); // Project only non-secret fields.
    }

    public async Task SaveAsync(string userId, SenderInput input, CancellationToken ct = default)
    {
        Validator.ValidateObject(input, new ValidationContext(input), true); // Validate outside the browser as well.
        var address = EmailJobRules.SingleAddress(input.Address); // No header injection or lists.
        var profile = profiles.SingleOrDefault(p => p.Id == input.TransportId) ?? throw new ArgumentException("Choose an available email service."); // Server-controlled server selection.
        var password = input.Password.Trim(); // App passwords are commonly copied with spaces.
        if (profile.Id == "gmail") password = password.Replace(" ", "", StringComparison.Ordinal); // Google formats app passwords in groups.
        if (string.IsNullOrWhiteSpace(password)) throw new ArgumentException("Enter an authorized SMTP app password."); // Never connect with an empty credential.
        var encrypted = Protector(userId).Protect(password); // Encrypt before writing anything to the database.
        await using var db = await factory.CreateDbContextAsync(ct); // Isolate the setting operation.
        var account = await db.SenderAccounts.FindAsync([userId], ct); // Only the authenticated user can update the row.
        if (account is null) { account = new SenderAccount { UserId = userId }; db.SenderAccounts.Add(account); } // One connection per user.
        account.TransportId = profile.Id; account.Address = address; account.ProtectedPassword = encrypted; account.UpdatedUtc = DateTime.UtcNow; // Change version to invalidate in-flight drafts.
        await db.SaveChangesAsync(ct); // Persist ciphertext only.
    }

    public async Task DisconnectAsync(string userId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct); // No external request is involved.
        await db.SenderAccounts.Where(a => a.UserId == userId).ExecuteDeleteAsync(ct); // Remove only this user's connection.
    }

    public async Task<SenderConnection?> ConnectAsync(string userId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Resolve only from the trusted server.
        var account = await db.SenderAccounts.AsNoTracking().SingleOrDefaultAsync(a => a.UserId == userId, ct); // Never load someone else's secret.
        if (account is null) return null; // Disconnected user cannot send.
        var profile = profiles.SingleOrDefault(p => p.Id == account.TransportId); // Configuration might have changed.
        if (profile is null) return null; // Fail closed if the provider is no longer allowed.
        try { return new(profile.Host, profile.Port, account.Address, Protector(userId).Unprotect(account.ProtectedPassword), profile.AllowAnonymous, account.UpdatedUtc); } // Decrypt only transiently for transport.
        catch (System.Security.Cryptography.CryptographicException) { return null; } // Lost/changed keys require reconnection, never reveal ciphertext.
    }
}
