using JobSeekerAutoSource.Domain;

namespace JobSeekerAutoSource.Application;

// The provider prepares a validated payload before the database reserves a slot.
public interface IApplicationProvider
{
    string AnalysisVersion { get; } // Model and prompt version for cached skip checks.
    string Source { get; } // Stable email source identifier.
    bool CanSubmit { get; } // Per-job mailbox and opt-in checks are enforced before sending.
    Task<PreparedApplication> PrepareAsync(JobPosting job, CandidateProfile profile, CancellationToken cancellationToken); // Analyze the job and prepare the validated message.
    Task<SubmissionResult> SubmitAsync(JobPosting job, PreparedApplication prepared, string resumePath, string attemptKey, CancellationToken cancellationToken); // Send exactly one email attempt.
}

// A preparation either contains explicit field values or a clear reason to skip.
public record PreparedApplication(Dictionary<string, string> Fields, string? SkipReason = null, Dictionary<string, string>? DisplayAnswers = null, DateTime? SenderVersion = null, bool DefinitiveSkip = false, JobMetadata? Metadata = null, string AnalysisKey = "")
{
    public static PreparedApplication Skip(string reason, bool definitive = false, JobMetadata? metadata = null) => new(new(), reason, DefinitiveSkip: definitive, Metadata: metadata); // Never send invalid or incomplete forms.
}

// A provider communicates success, known failure, or an ambiguous outcome.
public record SubmissionResult(ApplicationStatus Status, string Reason, string? ConfirmationId = null);

// Storage exposes only generated filenames and validated uploads.
public interface IResumeStorage
{
    Task<string> SaveAsync(Stream stream, string originalName, CancellationToken cancellationToken); // Validate and save a private file.
    string? Resolve(string? generatedName); // Return an existing path, or null.
    void Delete(string? generatedName); // Remove an owned generated file.
}
