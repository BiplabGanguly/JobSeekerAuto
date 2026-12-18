using JobSeekerAutoSource.Domain; // Reuse the stable state machine.

namespace JobSeekerAutoSource.Application;

// Explicit operations separate claims and network calls from storage details.
public interface IAutomationStore
{
    Task RecoverInterruptedAsync(CancellationToken ct); // Quarantine uncertain attempts at startup.
    Task<IReadOnlyList<string>> EnabledUsersAsync(CancellationToken ct); // Opted-in owners only.
    Task<IReadOnlyList<JobPosting>> JobsAsync(string userId, JobPreference preference, CancellationToken ct); // Synchronize approved catalog vacancies into this candidate's tracking queue.
    Task<bool> IsRetryableAsync(string userId, int jobId, string analysisKey, CancellationToken ct); // Never re-send a claimed job.
    Task<bool> HasRoomAsync(string userId, JobPreference preference, CancellationToken ct); // Save AI costs when the cap is reached.
    Task NoteAsync(string userId, JobPosting job, ApplicationStatus status, string reason, CancellationToken ct, string analysisKey = "", JobMetadata? metadata = null); // Record why a job waits or skips.
    Task<ClaimedApplication?> ClaimAsync(CandidateProfile profile, JobPreference preference, JobPosting job, PreparedApplication prepared, bool supported, CancellationToken ct); // Reserve the daily slot transactionally.
    Task<bool> StillEnabledAsync(ClaimedApplication claim, CancellationToken ct); // Check consent, job and sender just before external IO.
    Task CompleteAsync(int id, SubmissionResult result, bool releaseSlot, CancellationToken ct); // Persist the result and outcome outbox.
}

public record ClaimedApplication(int Id, string UserId, int JobId, string AttemptKey, string ResumePath, DateTime ProfileVersion, DateTime PreferenceVersion, DateTime JobVersion, DateTime? SenderVersion); // Exact committed versions.

// The worker processes only operator-approved database vacancies under the candidate’s explicit automation consent.
public sealed class AutomationCycle(IAutomationStore store, IWorkspaceStore workspace, IApplicationProvider provider, IResumeStorage resumes, ILogger<AutomationCycle> logger)
{
    public Task RecoverInterruptedAsync(CancellationToken ct) => store.RecoverInterruptedAsync(ct); // Called once at host startup.
    public async Task RunAsync(CancellationToken ct)
    {
        foreach (var userId in await store.EnabledUsersAsync(ct)) // No public feed is imported or contacted.
        {
            ct.ThrowIfCancellationRequested(); // Stop between candidates.
            try { await ProcessUserAsync(userId, ct); } // A single failed candidate does not stop the worker.
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } // Honor shutdown.
            catch (Exception ex) { logger.LogWarning("Candidate cycle failed ({ErrorType})", ex.GetType().Name); } // No personal details or raw model responses in logs.
        }
    }

    private async Task ProcessUserAsync(string userId, CancellationToken ct)
    {
        var profile = await workspace.GetProfileAsync(userId, ct); // Saved approved details.
        var preference = await workspace.GetPreferencesAsync(userId, ct); // Current automation consent and daily cap.
        if (profile is null || preference is null || !preference.AutoApplyEnabled) return; // Incomplete setup never sends.
        if (preference.AllowRealSubmissions && !await store.HasRoomAsync(userId, preference, ct)) return;
        foreach (var job in await store.JobsAsync(userId, preference, ct))
        {
            ct.ThrowIfCancellationRequested(); // Stop between jobs.
            try { if (await ProcessJobAsync(profile, preference, job, ct)) break; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } // Honor shutdown.
            catch (Exception ex) { logger.LogWarning("Queued job {JobId} failed ({ErrorType})", job.Id, ex.GetType().Name); } // Log ID and safe error type only.
        }
    }

    // Stop scanning once a real attempt consumes the slot.
    private async Task<bool> ProcessJobAsync(CandidateProfile profile, JobPreference preference, JobPosting job, CancellationToken ct)
    {
        var key = $"{job.UpdatedUtc.Ticks}:{profile.UpdatedUtc.Ticks}:{preference.UpdatedUtc.Ticks}:{provider.AnalysisVersion}"; // Reconsider a definitive skip only when the underlying evidence changes.
        if (!await store.IsRetryableAsync(profile.UserId, job.Id, key, ct)) return false; // Never retry terminal or already analyzed unchanged jobs.
        if (EmailJobRules.Reject(job, profile, preference) is string rejection)
        {
            await store.NoteAsync(profile.UserId, job, ApplicationStatus.Skipped, rejection, ct, key); // Deterministic filter before any AI request.
            return false;
        }
        if (resumes.Resolve(profile.ResumeFile) is null)
        {
            await store.NoteAsync(profile.UserId, job, ApplicationStatus.Skipped, "Upload an available résumé before applying.", ct); // No attachment, no send.
            return false;
        }
        if (job.Mode == SubmissionMode.Real && !preference.AllowRealSubmissions)
        {
            await store.NoteAsync(profile.UserId, job, ApplicationStatus.Pending, "Enable real HR emails in Job preferences.", ct); // Do not silently downgrade a real job to preview.
            return false;
        }
        if (!await store.HasRoomAsync(profile.UserId, preference, ct))
        {
            await store.NoteAsync(profile.UserId, job, ApplicationStatus.Pending, "Waiting for the next available application slot.", ct);
            return false;
        }
        PreparedApplication prepared; // A preparation is safe to reconsider because no message was sent.
        try { prepared = await provider.PrepareAsync(job, profile, ct); } // AI analysis and fact-constrained drafting.
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } // Honor shutdown.
        catch (Exception ex)
        {
            logger.LogWarning("Draft preparation failed for job {JobId} ({ErrorType})", job.Id, ex.GetType().Name); // No API response, credentials or description in logs.
            await store.NoteAsync(profile.UserId, job, ApplicationStatus.Skipped, "AI draft unavailable or invalid. Recheck Gemini configuration; the unchanged job may be reconsidered after five minutes.", ct); // Failed model never triggers SMTP.
            return false;
        }
        if (prepared.SkipReason is string reason)
        {
            await store.NoteAsync(profile.UserId, job, ApplicationStatus.Skipped, reason, ct, prepared.DefinitiveSkip ? key : "", prepared.Metadata); // Cache only definitive eligibility decisions.
            return false;
        }
        prepared = prepared with { AnalysisKey = key }; // Cache duplicate decisions using the exact evidence version.
        var claim = await store.ClaimAsync(profile, preference, job, prepared, provider.CanSubmit, ct); // Recheck live data and reserve atomically.
        if (claim is null) return false; // Pause, changed profile/account, daily cap or duplicate blocked the request.
        SubmissionResult outcome; // Persist the exact result after the network operation.
        var release = false; // Never release a slot if the message may have been sent.
        try
        {
            if (!await store.StillEnabledAsync(claim, ct))
            {
                outcome = new(ApplicationStatus.Skipped, "Consent, job, profile or sender changed before sending; no email was sent."); // No external IO occurred.
                release = true; // Safe to reconsider.
            }
            else
            {
                outcome = await provider.SubmitAsync(job, prepared, claim.ResumePath, claim.AttemptKey, ct); // Transaction is already closed.
                release = outcome.Status == ApplicationStatus.Skipped; // Provider returns Skipped only before any network request.
            }
        }
        catch (Exception ex)
        {
            outcome = new(ApplicationStatus.NeedsAttention, "Email delivery interrupted or uncertain; check Sent mail before retrying."); // Never blindly resend.
            logger.LogWarning("Send interrupted for job {JobId} ({ErrorType})", job.Id, ex.GetType().Name); // Safe diagnostic.
        }
        await store.CompleteAsync(claim.Id, outcome, release, CancellationToken.None); // Persist result even on graceful shutdown.
        logger.LogInformation("Queued job {JobId} outcome {Status} ({Mode})", job.Id, outcome.Status, job.Mode); // No mail body, address or profile values in logs.
        ct.ThrowIfCancellationRequested(); // Stop after saving the outcome.
        return job.Mode == SubmissionMode.Real && !release;
    }
}
