using JobSeekerAutoSource.Application;
using JobSeekerAutoSource.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobSeekerAutoSource.Infrastructure;

// Create a short-lived context for every action; a Blazor circuit never owns a long-lived EF context.
public sealed class WorkspaceStore(IDbContextFactory<JobDbContext> factory, IResumeStorage resumes) : IWorkspaceStore
{
    public async Task<CandidateProfile?> GetProfileAsync(string userId, CancellationToken ct = default) // Retrieve only one authenticated owner’s profile.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Create a fresh context.
        return await db.Profiles.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId, ct); // Never return another user's profile.
    }

    public async Task<JobPreference?> GetPreferencesAsync(string userId, CancellationToken ct = default) // Retrieve only one authenticated owner’s preferences.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Create a fresh context.
        return await db.Preferences.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId, ct); // Never return another user's preferences.
    }

    public async Task SaveProfileAsync(string userId, ProfileInput input, string? newResume, CancellationToken ct = default) // Persist explicit profile edits in a short transaction.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Use a short-lived tracked context.
        await using var transaction = await db.Database.BeginTransactionAsync(ct); // Serialize profile edits with claims.
        var profile = await db.Profiles.FindAsync([userId], ct); // Load by the authenticated owner's ID.
        if (profile is null) { profile = new() { UserId = userId }; db.Profiles.Add(profile); } // Create the owner's profile once.
        profile.FirstName = input.FirstName.Trim(); profile.LastName = input.LastName.Trim(); // Store explicit employer names.
        profile.Email = input.Email.Trim(); profile.Phone = input.Phone.Trim(); // Store approved contact details.
        profile.Skills = input.Skills.Trim(); profile.YearsExperience = input.YearsExperience; // Store stated experience and skills.
        profile.ScreeningAnswers = input.ScreeningAnswers.Trim(); // Store only explicitly supplied answers.
        if (newResume is not null) profile.ResumeFile = newResume; // Retain the existing file if none was uploaded.
        profile.UpdatedUtc = DateTime.UtcNow; // Allow the worker to detect stale prepared payloads.
        await db.SaveChangesAsync(ct); // Commit changes to the database.
        await transaction.CommitAsync(ct); // Release the write lock.
    }

    public async Task SavePreferencesAsync(string userId, PreferencesInput input, CancellationToken ct = default) // Persist explicit preference edits in a short transaction.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Use a short-lived tracked context.
        await using var transaction = await db.Database.BeginTransactionAsync(ct); // Serialize preference edits with claims.
        var preference = await db.Preferences.FindAsync([userId], ct); // Find the owner's settings.
        if (preference is null) { preference = new() { UserId = userId }; db.Preferences.Add(preference); } // Create the owner's settings once.
        preference.Titles = input.Titles.Trim(); preference.Locations = input.Locations.Trim(); // Copy approved title and location lists.
        preference.UseLocation = input.UseLocation;
        preference.Arrangement = input.Arrangement; preference.RemoteCountry = input.RemoteCountry.Trim(); // Copy remote eligibility.
        preference.Employment = input.Employment; preference.Level = input.Level; // Copy employment constraints.
        preference.DailyLimit = input.DailyLimit; preference.TimeZoneId = input.TimeZoneId.Trim(); // Copy cap and local time zone.
        preference.AutoApplyEnabled = input.AutoApplyEnabled; preference.AllowRealSubmissions = input.AllowRealSubmissions; // Store explicit opt-ins.
        preference.UpdatedUtc = DateTime.UtcNow; // Detect edits during question preparation.
        await db.SaveChangesAsync(ct); // Save the owner settings.
        await transaction.CommitAsync(ct); // Release the write lock.
    }

    public async Task SetEnabledAsync(string userId, bool enabled, CancellationToken ct = default) // Change the automation consent flag without overwriting preferences.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Use a fresh context.
        var count = await db.Preferences.Where(x => x.UserId == userId).ExecuteUpdateAsync(x => x.SetProperty(p => p.AutoApplyEnabled, enabled).SetProperty(p => p.UpdatedUtc, DateTime.UtcNow), ct); // Atomically update only this user.
        if (count == 0) throw new ArgumentException("Save preferences before enabling automation."); // Onboarding must save preferences before pausing or resuming.
    }

    // Before Gemini decisions were marked explicitly, these reasons were written only after analysis.
    private static readonly string[] LegacyAnalysisReasons =
    [
        "Company and role could not be verified in the job post.", "Job title does not match your preferences.",
        "Work arrangement is unknown or outside your preferences.", "Remote country eligibility cannot be established.",
        "Advertised location does not match your preferences.", "Employment type is unknown or outside your preferences.",
        "Experience requirements are unknown or exceed your saved profile.", "Required skills could not be verified against your profile.",
        "No relevant saved skills found.", "Already attempted this recruiter, company and position.",
        "Synthetic test recipient is preview-only.", "Sender connection changed before sending; no email was sent.",
        "Consent, job, profile or sender changed before sending; no email was sent.",
        "Résumé or recipient changed before sending; no email was sent."
    ];

    public async Task<HistoryPage> HistoryAsync(string userId, int page = 1, string search = "", string status = "", CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var zone = await db.Preferences.Where(p => p.UserId == userId).Select(p => p.TimeZoneId).SingleOrDefaultAsync(ct) ?? "UTC";
        var activity = db.Applications.AsNoTracking().Where(a => a.UserId == userId && a.Job.OwnerId == userId
            && a.Job.Source == EmailJobRules.Source &&
            (a.ReservedUtc != null || a.SentUtc != null || a.AnalysisKey.StartsWith("gemini:") ||
             a.AnalysisKey.StartsWith("match:") || a.Reason.StartsWith("Gemini found ") ||
             a.Reason.StartsWith("Gemini could not establish ") || LegacyAnalysisReasons.Contains(a.Reason)));
        var sent = activity.Where(a => a.Mode == SubmissionMode.Real && a.Status == ApplicationStatus.Submitted && a.SentUtc != null);
        var dates = await sent.Select(a => a.SentUtc!.Value).ToListAsync(ct);
        var filtered = status switch
        {
            "sent" => sent,
            "unsent" => activity.Where(a => a.Mode == SubmissionMode.Simulated || a.Status == ApplicationStatus.Skipped ||
                a.Status == ApplicationStatus.Failed || a.Status == ApplicationStatus.Pending),
            "unknown" => activity.Where(a => a.Mode == SubmissionMode.Real && (a.Status == ApplicationStatus.NeedsAttention ||
                (a.Status == ApplicationStatus.Submitted && a.SentUtc == null))),
            "preview" => activity.Where(a => a.Mode == SubmissionMode.Simulated && a.Status == ApplicationStatus.Submitted),
            _ when Enum.TryParse<ApplicationStatus>(status, out var state) => activity.Where(a => a.Status == state),
            _ => activity
        };
        var term = search.Trim();
        if (term.Length > 0)
            filtered = filtered.Where(a => (a.EmailCompany == "" ? a.Job.Employer : a.EmailCompany).Contains(term)
                || (a.EmailRole == "" ? a.Job.Title : a.EmailRole).Contains(term)
                || (a.RecruiterEmail == "" ? a.Job.HrEmail : a.RecruiterEmail).Contains(term));
        var total = await filtered.CountAsync(ct);
        page = Math.Clamp(page, 1, HistoryPage.PageCount(total));
        var items = await filtered.Include(a => a.Job).OrderByDescending(a => a.UpdatedUtc).ThenByDescending(a => a.Id)
            .Skip((page - 1) * HistoryPage.Size).Take(HistoryPage.Size).ToListAsync(ct);
        return new(items, page, total, zone, ApplicationTracking.DailyTotals(dates, zone, DateTime.UtcNow));
    }
    public async Task<DashboardData> DashboardAsync(string userId, CancellationToken ct = default) // Collect owner-specific metrics in a single use case.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Use a fresh context.
        var profile = await db.Profiles.FindAsync([userId], ct); // Find this owner's profile.
        var preference = await db.Preferences.FindAsync([userId], ct); // Find this owner's settings.
        var (start, end) = Rules.DayBounds(DateTime.UtcNow, preference?.TimeZoneId ?? "UTC"); // Use the configured local day.
        var today = db.Applications.Where(x => x.UserId == userId && x.ReservedUtc >= start && x.ReservedUtc < end); // Include reserved attempts.
        var submitted = await db.Applications.CountAsync(x => x.UserId == userId && x.Status == ApplicationStatus.Submitted && x.UpdatedUtc >= start && x.UpdatedUtc < end, ct); // Count successes by completion time, not reservation time.
        var sent = db.Applications.Where(a => a.UserId == userId && a.Status == ApplicationStatus.Submitted && a.Mode == SubmissionMode.Real && a.SentUtc != null); // Real HR mail accepted by SMTP only.
        var todaySent = await sent.CountAsync(a => a.SentUtc >= start && a.SentUtc < end, ct); // Count by the candidate's calendar day and acceptance time.
        var totalSent = await sent.CountAsync(ct); // Lifetime real accepted applications.
        var previews = await db.Applications.CountAsync(a => a.UserId == userId && a.Job.Source == EmailJobRules.Source && a.Mode == SubmissionMode.Simulated && a.Status == ApplicationStatus.Submitted && a.UpdatedUtc >= start && a.UpdatedUtc < end, ct); // Keep previews separate from sent mail.
        var reserved = await today.CountAsync(ct); // Attempts consume the cap even if ambiguous.
        DateTime? nextMail = null;
        if (preference is { AllowRealSubmissions: true, DailyLimit: >= 1 and <= 10 })
        {
            nextMail = await AutomationStore.NextMailAsync(db, userId, preference.DailyLimit, ct);
            if (reserved >= preference.DailyLimit && (nextMail is null || nextMail < end)) nextMail = end;
        }
        var recent = await db.Applications.AsNoTracking().Include(x => x.Job).Where(x => x.UserId == userId).OrderByDescending(x => x.UpdatedUtc).ThenByDescending(x => x.Id).Take(5).ToListAsync(ct); // Only the owner's recent activity.
        return new(profile is not null && resumes.Resolve(profile.ResumeFile) is not null, preference is not null, preference?.AutoApplyEnabled ?? false, preference?.AllowRealSubmissions ?? false, submitted, todaySent, previews, totalSent, reserved, preference?.DailyLimit ?? 0, preference?.TimeZoneId ?? "UTC", recent, nextMail); // Build a detached dashboard snapshot; no EF context crosses into the UI.
    }
}
