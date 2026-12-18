using JobSeekerAutoSource.Application;
using JobSeekerAutoSource.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobSeekerAutoSource.Infrastructure;

// SQL Server serializable claims guard the quota; the claim transaction reserves the slot and unique user/job row together.
public sealed class AutomationStore(IDbContextFactory<JobDbContext> factory, IResumeStorage resumes, ScrapedPostWindow window) : IAutomationStore
{
    public async Task RecoverInterruptedAsync(CancellationToken ct) // Quarantine any requests whose final outcome was never saved.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Open a short-lived context.
        await db.Applications.Where(x => x.Status == ApplicationStatus.Submitting).ExecuteUpdateAsync(x => x // Update interrupted rows in a single database statement.
            .SetProperty(a => a.Status, ApplicationStatus.NeedsAttention) // Require reconciliation, never an automatic resend.
            .SetProperty(a => a.Reason, "Host stopped during submission; reconcile before any retry.") // Expose a clear explanation in history.
            .SetProperty(a => a.EmailStatus, a => a.EmailStatus == ApplicationEmailStatus.AwaitingOutcome ? ApplicationEmailStatus.Pending : a.EmailStatus) // Queue an outcome email for new-format interrupted attempts only.
            .SetProperty(a => a.UpdatedUtc, DateTime.UtcNow), ct); // Never resend an ambiguous application.
    }

    public async Task<IReadOnlyList<string>> EnabledUsersAsync(CancellationToken ct) // Enumerate only accounts with explicit permission.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Read enabled owners.
        return await db.Preferences.AsNoTracking().Where(x => x.AutoApplyEnabled).Select(x => x.UserId).ToListAsync(ct); // A detached projection returns only account keys, not unnecessary personal fields.
    }

    public async Task<IReadOnlyList<JobPosting>> JobsAsync(string userId, JobPreference preference, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Fresh catalog and owner snapshots.
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct); // Serialize imports with application claims.
        var livePreference = await db.Preferences.FindAsync([userId], ct); // Re-read candidate consent inside the transaction.
        if (livePreference is null || !livePreference.AutoApplyEnabled || livePreference.UpdatedUtc != preference.UpdatedUtc) return []; // A changed or paused owner cannot import jobs.
        var now = DateTime.UtcNow; // Shared timestamp for validation and updates.
        var today = window.Today(now); var cutoff = today.AddDays(-21); // Inclusive operator-local date range.
        var candidates = await db.JobsScrapData.AsNoTracking().Where(v => v.PostedDate >= cutoff && v.PostedDate <= today).OrderByDescending(v => v.PostedDate).ThenBy(v => v.Id).ToListAsync(ct); // Indexed date-only query.
        var jobs = await db.Jobs.Where(j => j.OwnerId == userId && j.Source == EmailJobRules.Source).ToListAsync(ct); // Owner-specific snapshots.
        var reserved = (await db.Applications.Where(a => a.UserId == userId && a.ReservedUtc != null).Select(a => a.JobPostingId).ToListAsync(ct)).ToHashSet(); // Never mutate attempted history.
        var results = new List<JobPosting>(); // Unclaimed current rows.
        var kept = new HashSet<JobPosting>(); // Keep current snapshots open.
        var dedup = new HashSet<string>(StringComparer.Ordinal); // Exact duplicate raw posts.
        var mode = livePreference.AllowRealSubmissions ? SubmissionMode.Real : SubmissionMode.Simulated; // Separate preview and real histories.
        foreach (var vacancy in candidates)
        {
            if (!EmailJobRules.Valid(vacancy, window, now)) continue; // Invalid addresses and dates never reach Gemini or SMTP.
            var snapshot = EmailJobRules.Snapshot(vacancy, userId, mode, now); // Copy trusted row fields, no model guesses.
            if (!dedup.Add(snapshot.ExternalId)) continue; // One identical post per owner and mode.
            var linked = jobs.FirstOrDefault(j => j.ScrapDataId == vacancy.Id && j.Mode == mode); // Preserve source identity after edits.
            var same = jobs.FirstOrDefault(j => j.ExternalId == snapshot.ExternalId); // Also recognize exact duplicate content.
            if ((linked is not null && reserved.Contains(linked.Id)) || (same is not null && reserved.Contains(same.Id))) continue; // Never resend a claimed row.
            if (linked is not null && same is not null && linked != same) continue; // Conflicting source identities are blocked.
            var job = linked ?? same; // Refresh only unclaimed snapshots.
            if (job is null) { db.Jobs.Add(snapshot); jobs.Add(snapshot); job = snapshot; } // New private snapshot.
            else if (!job.IsOpen || !EmailJobRules.MatchesCatalog(job, vacancy, window, now) || job.ExternalId != snapshot.ExternalId)
            {
                job.ScrapDataId = vacancy.Id; job.PostedDate = vacancy.PostedDate; job.ExternalId = snapshot.ExternalId; job.HrEmail = snapshot.HrEmail; job.Description = snapshot.Description; // Refresh changed source data.
                job.Employer = snapshot.Employer; job.Title = snapshot.Title; job.Location = ""; job.ApplicationUrl = ""; job.IsOpen = true; job.UpdatedUtc = now; // Reset analysis on changed post.
            }
            kept.Add(job); results.Add(job); // Newest valid posts first.
        }
        foreach (var stale in jobs.Where(j => j.IsOpen && !kept.Contains(j) && !reserved.Contains(j.Id)))
        {
            stale.IsOpen = false; stale.UpdatedUtc = now; // Old manual jobs, removed and unapproved vacancies no longer dispatch.
            var record = await db.Applications.SingleOrDefaultAsync(a => a.UserId == userId && a.JobPostingId == stale.Id, ct); // Update any never-claimed pending history.
            if (CanReconsider(record) && record is not null) { record.Status = ApplicationStatus.Skipped; record.Reason = "Post removed, outside the 21-day window, invalid or no longer in your selected sending mode."; record.UpdatedUtc = now; record.AnalysisKey = ""; } // Explain withdrawal without erasing history.
        }
        await db.SaveChangesAsync(ct); // Assign new private IDs and persist refreshed snapshots.
        await tx.CommitAsync(ct); // No database transaction remains open during AI or SMTP.
        return results; // Candidate-specific tracking rows, not the raw global catalog.
    }

    public async Task<bool> IsRetryableAsync(string userId, int jobId, string analysisKey, CancellationToken ct) // Check whether this candidate already attempted this job.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Look up only the user/job pair.
        var record = await db.Applications.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId && x.JobPostingId == jobId, ct); // Find the unique candidate/job result.
        if (!CanReconsider(record)) return false; // Never retry a claimed job.
        if (record?.AnalysisKey == analysisKey || record?.AnalysisKey == "gemini:" + analysisKey) return false;
        return record is null || !record.Reason.StartsWith("AI draft unavailable", StringComparison.Ordinal) || record.UpdatedUtc <= DateTime.UtcNow.AddMinutes(-5); // Back off on AI service failures.
    }

    public async Task<bool> HasRoomAsync(string userId, JobPreference preference, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Non-reserving quota precheck.
        return await SlotAvailableAsync(db, userId, preference, DateTime.UtcNow, ct);
    }

    internal static async Task<DateTime?> NextMailAsync(JobDbContext db, string userId, int limit, CancellationToken ct)
    {
        var last = await db.Applications.Where(a => a.UserId == userId && a.Mode == SubmissionMode.Real && a.ReservedUtc != null)
            .MaxAsync(a => a.SentUtc ?? a.ReservedUtc, ct);
        return last?.Add(Rules.MailInterval(limit));
    }

    private static async Task<bool> SlotAvailableAsync(JobDbContext db, string userId, JobPreference preference, DateTime now, CancellationToken ct)
    {
        if (preference.DailyLimit is < 1 or > 10) return false;
        var (start, end) = Rules.DayBounds(now, preference.TimeZoneId);
        var attempts = db.Applications.Where(a => a.UserId == userId && a.ReservedUtc != null);
        if (await attempts.CountAsync(a => a.ReservedUtc >= start && a.ReservedUtc < end, ct) >= preference.DailyLimit) return false;
        if (!preference.AllowRealSubmissions) return true;
        if (await attempts.AnyAsync(a => a.Mode == SubmissionMode.Real && a.Status == ApplicationStatus.Submitting, ct)) return false;
        return !(await NextMailAsync(db, userId, preference.DailyLimit, ct) > now);
    }

    private static void ApplyMetadata(JobPosting job, JobMetadata metadata)
    {
        job.Employer = string.IsNullOrWhiteSpace(metadata.Company) ? "Not identified" : metadata.Company; // Unknown values remain visibly unknown.
        job.Title = string.IsNullOrWhiteSpace(metadata.Title) ? "Not identified" : metadata.Title; // Never invent a role.
        job.Location = metadata.Location; job.ApplicationUrl = Rules.PublicApplyUrl(metadata.ApplyUrl); // Store only validated source facts.
    }

    private static bool CanReconsider(ApplicationRecord? record) => record is null || (record.ReservedUtc is null && record.Status is ApplicationStatus.Pending or ApplicationStatus.Skipped); // Terminal states never retry.

    public async Task NoteAsync(string userId, JobPosting job, ApplicationStatus status, string reason, CancellationToken ct, string analysisKey = "", JobMetadata? metadata = null) // Save a retryable pending or skipped reason without reserving an attempt.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Create a fresh tracked context.
        await using var tx = await db.Database.BeginTransactionAsync(ct); // Serialize with claims.
        var enabled = await db.Preferences.AnyAsync(x => x.UserId == userId && x.AutoApplyEnabled, ct); // Do not create history after pause.
        var catalog = job.ScrapDataId is int catalogId ? await db.JobsScrapData.FindAsync([catalogId], ct) : null; // Reconfirm the source row (even direct SQL edits).
        if (!enabled || !EmailJobRules.MatchesCatalog(job, catalog, window, DateTime.UtcNow) || !await db.Jobs.AnyAsync(j => j.Id == job.Id && j.OwnerId == userId && j.Source == EmailJobRules.Source && j.IsOpen, ct)) return; // Check ownership and cancellation in the transaction.
        var record = await db.Applications.SingleOrDefaultAsync(x => x.UserId == userId && x.JobPostingId == job.Id, ct); // Check unique pair.
        if (!CanReconsider(record)) return; // Never override a sent or uncertain attempt.
        if (metadata is not null)
        {
            analysisKey = "gemini:" + analysisKey;
            var tracked = await db.Jobs.SingleAsync(j => j.Id == job.Id && j.OwnerId == userId && j.UpdatedUtc == job.UpdatedUtc, ct); // Persist only matching unclaimed snapshot.
            ApplyMetadata(tracked, metadata); // Trace Gemini's literal source extraction.
        }

        if (record is null) { record = new() { UserId = userId, JobPostingId = job.Id, Mode = job.Mode }; db.Applications.Add(record); } // Create the initial history row.
        if (record.Status != status || record.Reason != reason || record.AnalysisKey != analysisKey || reason.StartsWith("AI draft unavailable", StringComparison.Ordinal)) { record.Status = status; record.Reason = reason; record.AnalysisKey = analysisKey; record.UpdatedUtc = DateTime.UtcNow; } // Avoid moving unchanged skips to the top every cycle.
        await db.SaveChangesAsync(ct); // Save the explanation.
        await tx.CommitAsync(ct); // Release the lock.
    }

    public async Task<ClaimedApplication?> ClaimAsync(CandidateProfile profile, JobPreference preference, JobPosting job, PreparedApplication prepared, bool supported, CancellationToken ct) // Reserve the candidate’s daily slot and unique attempt atomically.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Use a short-lived context.
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct); // SQL Server serializable isolation protects claim and daily count from concurrent writes.
        var currentPref = await db.Preferences.FindAsync([profile.UserId], ct); // Read fresh consent and cap inside the transaction.
        var currentProfile = await db.Profiles.FindAsync([profile.UserId], ct); // Read fresh profile and file.
        var currentJob = await db.Jobs.FindAsync([job.Id], ct); // Verify the job is still queued.
        if (!supported || currentPref is null || currentProfile is null || currentJob is null || !currentPref.AutoApplyEnabled || !currentJob.IsOpen) return null; // Reject missing or disabled prerequisites inside the transaction.
        if (currentPref.UpdatedUtc != preference.UpdatedUtc || currentProfile.UpdatedUtc != profile.UpdatedUtc || currentJob.UpdatedUtc != job.UpdatedUtc) return null; // Prepared payload is stale; retry next cycle.
        if ((currentJob.Mode == SubmissionMode.Real) != currentPref.AllowRealSubmissions) return null; // Select demo or real mode from the candidate's consent.
        var catalog = currentJob.ScrapDataId is int catalogId ? await db.JobsScrapData.FindAsync([catalogId], ct) : null; // Re-read the source within the claim transaction.
        if (!EmailJobRules.MatchesCatalog(currentJob, catalog, window, DateTime.UtcNow)) return null; // A withdrawn, expired or changed vacancy must not send.
        if (EmailJobRules.Reject(currentJob, currentProfile, currentPref) is not null) return null; // Recheck ownership, title and explicit location.
        var sender = currentJob.Mode == SubmissionMode.Real ? await db.SenderAccounts.FindAsync([profile.UserId], ct) : null; // Resolve the current sender inside the reservation transaction.
        if (currentJob.Mode == SubmissionMode.Real && (sender is null || sender.UpdatedUtc != prepared.SenderVersion || sender.Address != prepared.Fields.GetValueOrDefault("From"))) return null; // A changed/disconnected sender invalidates the draft.
        var path = resumes.Resolve(currentProfile.ResumeFile); // Do not reserve a missing file.
        if (path is null) return null; // Do not reserve a slot if storage no longer contains the résumé.
        var record = await db.Applications.SingleOrDefaultAsync(x => x.UserId == profile.UserId && x.JobPostingId == job.Id, ct); // Find or create the unique application.
        if (!CanReconsider(record)) return null; // Pending/skipped can be reconsidered; other states cannot.
        if (record is null) { record = new() { UserId = profile.UserId, JobPostingId = job.Id, Mode = job.Mode }; db.Applications.Add(record); } // Create the pending application.
        if (prepared.Metadata is not JobMetadata metadata || string.IsNullOrWhiteSpace(metadata.Company) || string.IsNullOrWhiteSpace(metadata.Title)) return null; // Verified Gemini extraction required.
        if (!EmailJobRules.MatchesLocation(currentPref, metadata.Location)) return null;
        ApplyMetadata(currentJob, metadata); // Persist exact identified employer, title and optional link.
        var roleKey = EmailJobRules.RecipientRoleKey(currentJob.HrEmail, metadata.Company, metadata.Title); // Normalize repeated copies of the same role.
        if (await db.Applications.AnyAsync(a => a.UserId == profile.UserId && a.Mode == currentJob.Mode && a.RecipientRoleKey == roleKey, ct))
        {
            record.Status = ApplicationStatus.Skipped; record.Reason = "Already attempted this recruiter, company and position."; record.AnalysisKey = "gemini:" + prepared.AnalysisKey; record.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return null; // No slot consumed.
        }
        var now = DateTime.UtcNow; // Capture the actual reservation time.
        if (!await SlotAvailableAsync(db, profile.UserId, currentPref, now, ct))
        {
            record.Status = ApplicationStatus.Pending; record.Reason = "Waiting for the next available application slot."; record.UpdatedUtc = now;
            record.AnalysisKey = "gemini:waiting";
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); // Save the visible pending reason.
            return null;
        }
        record.Status = ApplicationStatus.Submitting; record.Reason = "Submission slot reserved."; // Claim before making any request.
        record.ReservedUtc = now; record.UpdatedUtc = now; record.AttemptKey = Guid.NewGuid().ToString("N"); // Reserve daily slot and stable attempt key.
        record.SenderVersion = sender?.UpdatedUtc; // Bind the notification to the original sender connection.
        record.AnalysisKey = EmailJobRules.MatchKey(currentProfile, currentPref);
        record.EmailRecipient = sender?.Address ?? await db.Users.Where(u => u.Id == profile.UserId).Select(u => u.Email).SingleOrDefaultAsync(ct) ?? ""; // Real outcomes go to the original connected sender; previews use the owner address.
        record.RecipientRoleKey = roleKey; // Unique index protects matching recipient/company/role attempts.
        record.RecruiterEmail = currentJob.HrEmail; // Immutable destination, even if the operator changes the source later.
        record.EmailCompany = currentJob.Employer; record.EmailRole = currentJob.Title; // Remember the exact company and position.
        record.EmailApplyUrl = Rules.PublicApplyUrl(currentJob.ApplicationUrl); // Use the actual public link when available.
        record.EmailInformation = ApplicationEmail.FormatInformation(prepared, path); // Snapshot only the validated fields prepared for this attempt.
        record.EmailStatus = ApplicationEmailStatus.AwaitingOutcome; // Do not send until the result is persisted.
        record.EmailProcessedUtc = null; record.EmailDeliveryNote = ""; // Clear any unused previous snapshot state.
        await db.SaveChangesAsync(ct); // Unique constraint is the final duplicate defense.
        await tx.CommitAsync(ct); // No transaction remains open during the network call.
        return new(record.Id, profile.UserId, job.Id, record.AttemptKey, path, profile.UpdatedUtc, preference.UpdatedUtc, job.UpdatedUtc, sender?.UpdatedUtc); // Pass the committed attempt snapshot to the provider call.
    }

    public async Task<bool> StillEnabledAsync(ClaimedApplication claim, CancellationToken ct) // Check for a pause or changed data before external I/O begins.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Last read before sending.
        var pref = await db.Preferences.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == claim.UserId, ct); // Recheck latest consent.
        var profile = await db.Profiles.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == claim.UserId, ct); // Recheck latest profile.
        var job = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == claim.JobId, ct); // Recheck latest listing.
        var catalog = job?.ScrapDataId is int catalogId ? await db.JobsScrapData.AsNoTracking().SingleOrDefaultAsync(v => v.Id == catalogId, ct) : null; // Last check after AI and reservation, before SMTP.
        var sender = claim.SenderVersion.HasValue ? await db.SenderAccounts.AsNoTracking().SingleOrDefaultAsync(a => a.UserId == claim.UserId, ct) : null; // Detect credential changes before real IO.
        return pref is not null && profile is not null && job is not null && job.OwnerId == claim.UserId && job.Source == EmailJobRules.Source && job.UpdatedUtc == claim.JobVersion && (claim.SenderVersion is null || sender?.UpdatedUtc == claim.SenderVersion) && pref.AutoApplyEnabled && pref.UpdatedUtc == claim.PreferenceVersion && // An owner, profile, opt-in and open job must all remain valid.
            profile.UpdatedUtc == claim.ProfileVersion && job.IsOpen && (job.Mode == SubmissionMode.Real) == pref.AllowRealSubmissions && EmailJobRules.MatchesCatalog(job, catalog, window, DateTime.UtcNow) && File.Exists(claim.ResumePath); // Also verify the exact prepared profile and private file still exist.
    }

    public async Task CompleteAsync(int id, SubmissionResult result, bool releaseSlot, CancellationToken ct) // Persist one result after the external request finishes.
    {
        await using var db = await factory.CreateDbContextAsync(ct); // Use a fresh context after the network call.
        var record = await db.Applications.FindAsync([id], ct); // Load the claimed record.
        if (record is null || record.Status != ApplicationStatus.Submitting) return; // Never overwrite an already reconciled record.
        record.Status = result.Status; record.Reason = result.Reason; record.ConfirmationId = result.ConfirmationId; // Save outcome and optional employer ID.
        record.UpdatedUtc = DateTime.UtcNow; // Show the latest activity.
        if (result.Status == ApplicationStatus.Submitted && record.Mode == SubmissionMode.Real) record.SentUtc = record.UpdatedUtc; // Only actual SMTP-accepted HR applications count as sent.
        if (releaseSlot)
        {
            record.ReservedUtc = null; record.AttemptKey = null; // Release only when no request was made.
            record.RecipientRoleKey = null; // Release duplicate key only before external IO.
            record.SenderVersion = null; // Release the old sender snapshot.
            record.EmailStatus = ApplicationEmailStatus.NotQueued; // No attempt occurred; avoid sending misleading or repeated emails.
            record.RecruiterEmail = record.EmailRecipient = record.EmailCompany = record.EmailRole = record.EmailApplyUrl = record.EmailInformation = ""; // Remove the unused private snapshot.
        }
        else if (record.EmailStatus == ApplicationEmailStatus.AwaitingOutcome) record.EmailStatus = ApplicationEmailStatus.Pending; // Atomically queue one notification with the outcome.
        await db.SaveChangesAsync(ct); // Persist the outcome and pending email together.
    }
}
