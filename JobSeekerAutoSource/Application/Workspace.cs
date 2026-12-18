using System.ComponentModel.DataAnnotations;
using JobSeekerAutoSource.Domain;

namespace JobSeekerAutoSource.Application;

// UI input models contain validation but never let a form change its owner or storage filename.
public sealed class ProfileInput
{
    [Required, StringLength(100)] public string FirstName { get; set; } = ""; // Explicit first name.
    [Required, StringLength(100)] public string LastName { get; set; } = ""; // Explicit last name.
    [Required, EmailAddress, StringLength(255)] public string Email { get; set; } = ""; // Employer contact address.
    [Required, Phone, StringLength(50)] public string Phone { get; set; } = ""; // Employer contact phone.
    [Required, StringLength(2000)] public string Skills { get; set; } = ""; // Comma-separated skills.
    [Range(0, 80)] public decimal YearsExperience { get; set; } // Do not assume an experience value.
    [StringLength(16000)] public string ScreeningAnswers { get; set; } = ""; // Explicit answer lines.
}

public sealed class PreferencesInput
{
    [Required, StringLength(1000)] public string Titles { get; set; } = ""; // Titles chosen by the candidate.
    [StringLength(1000)] public string Locations { get; set; } = ""; // Location names, comma-separated.
    public bool UseLocation { get; set; }
    public WorkArrangement Arrangement { get; set; } = WorkArrangement.OnSite; // Desired work mode.
    [StringLength(100)] public string RemoteCountry { get; set; } = ""; // Explicit remote work country.
    public EmploymentType Employment { get; set; } = EmploymentType.FullTime; // Desired employment type.
    public ExperienceLevel Level { get; set; } = ExperienceLevel.Junior; // Desired experience level.
    [Range(1, 10)] public int DailyLimit { get; set; } = 2; // Conservative configurable daily cap.
    [Required, StringLength(100)] public string TimeZoneId { get; set; } = "Asia/Kolkata"; // IANA or Windows time zone.
    public bool AutoApplyEnabled { get; set; } // Opt-in checkbox defaults off.
    public bool AllowRealSubmissions { get; set; } // Separate explicit real submission checkbox.
}

// A dashboard snapshot is detached from EF and safe to display.
public record DashboardData(bool HasProfile, bool HasPreferences, bool Enabled, bool RealEnabled, int TodaySubmitted, int TodayRealEmails, int TodayPreviews, int TotalRealEmails, int TodayReserved, int Limit, string TimeZoneId, IReadOnlyList<ApplicationRecord> Recent, DateTime? NextMailUtc = null);

// All operations require the server-resolved authenticated account ID.
public interface IWorkspaceStore
{
    Task<CandidateProfile?> GetProfileAsync(string userId, CancellationToken ct = default); // Read this account's profile only.
    Task<JobPreference?> GetPreferencesAsync(string userId, CancellationToken ct = default); // Read this account's preferences only.
    Task SaveProfileAsync(string userId, ProfileInput input, string? newResume, CancellationToken ct = default); // Persist approved details.
    Task SavePreferencesAsync(string userId, PreferencesInput input, CancellationToken ct = default); // Persist approved rules.
    Task SetEnabledAsync(string userId, bool enabled, CancellationToken ct = default); // Pause or resume without editing other fields.
    Task<HistoryPage> HistoryAsync(string userId, int page, string search, string status, CancellationToken ct = default);
    Task<DashboardData> DashboardAsync(string userId, CancellationToken ct = default); // Owner-scoped statistics.
}

// Application validation is shared by every caller, not embedded in a Razor component.
public sealed class CandidateWorkspace(IWorkspaceStore store, IResumeStorage resumes)
{
    public Task<CandidateProfile?> ProfileAsync(string id, CancellationToken ct = default) => store.GetProfileAsync(id, ct); // Owner-scoped profile.
    public Task<JobPreference?> PreferencesAsync(string id, CancellationToken ct = default) => store.GetPreferencesAsync(id, ct); // Owner-scoped rules.
    public Task<HistoryPage> HistoryAsync(string id, int page, string search, string status, CancellationToken ct = default) =>
        store.HistoryAsync(id, page, search, status, ct);
    public Task<DashboardData> DashboardAsync(string id, CancellationToken ct = default) => store.DashboardAsync(id, ct); // Owner-scoped dashboard.

    public async Task SaveProfileAsync(string id, ProfileInput input, Stream? resume, string? fileName, CancellationToken ct = default) // Validate and persist the signed-in candidate’s approved details.
    {
        Validator.ValidateObject(input, new ValidationContext(input), true); // Enforce constraints even outside UI validation.
        Rules.Answers(input.ScreeningAnswers); // Reject duplicate or malformed answer lines.
        if (Rules.List(input.Skills).Length == 0) throw new ArgumentException("Enter at least one skill."); // A list containing only commas is not a meaningful skill list.
        string? newName = null; // Null means retain the existing file.
        if (resume is not null) newName = await resumes.SaveAsync(resume, fileName ?? "", ct); // Validate the private upload.
        try { await store.SaveProfileAsync(id, input, newName, ct); } // Persist the generated name only.
        catch { if (newName is not null) resumes.Delete(newName); throw; } // Do not leave failed uploads behind.
        // Old generated files are retained privately until manually cleaned to avoid deleting a file mid-submission.
    }

    public async Task SavePreferencesAsync(string id, PreferencesInput input, CancellationToken ct = default) // Validate preferences before allowing the worker to use them.
    {
        Validator.ValidateObject(input, new ValidationContext(input), true); // Apply the same server-side rules.
        if (Rules.List(input.Titles).Length == 0) throw new ArgumentException("Enter at least one target title."); // Require at least one actual target title.
        if (input.UseLocation && Rules.List(input.Locations).Length == 0)
            throw new ArgumentException("Enter at least one preferred location or turn off location filtering.");
        if (!Enum.IsDefined(input.Arrangement) || input.Arrangement == WorkArrangement.Unknown || !Enum.IsDefined(input.Employment) || input.Employment == EmploymentType.Unknown || !Enum.IsDefined(input.Level) || input.Level == ExperienceLevel.Unknown) // Reject unknown or forged enum values from any caller.
            throw new ArgumentException("Choose known employment, experience and arrangement values."); // Provide the correction required before saving.
        try { _ = Rules.DayBounds(DateTime.UtcNow, input.TimeZoneId); } // Check the requested time zone.
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { throw new ArgumentException("Enter a valid time zone, such as Asia/Kolkata."); } // Convert system time-zone errors into a candidate-friendly message.
        if (input.AutoApplyEnabled) await RequireReadyAsync(id, ct); // Automation needs a complete profile and available résumé.
        await store.SavePreferencesAsync(id, input, ct); // Save preferences after validation.
    }

    public async Task SetEnabledAsync(string id, bool enabled, CancellationToken ct = default) // Change the opt-in flag through a shared use case.
    {
        if (enabled) await RequireReadyAsync(id, ct); // Resume only when prerequisites still exist.
        await store.SetEnabledAsync(id, enabled, ct); // Change only the automation flag.
    }

    private async Task RequireReadyAsync(string id, CancellationToken ct) // Enforce onboarding prerequisites for either enable action.
    {
        var profile = await store.GetProfileAsync(id, ct); // Retrieve approved candidate details.
        if (profile is null || resumes.Resolve(profile.ResumeFile) is null) throw new ArgumentException("Save your profile and upload a résumé before enabling auto-apply."); // Do not enable submissions until the saved résumé is actually available.
    }

}
