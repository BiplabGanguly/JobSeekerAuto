using System.ComponentModel.DataAnnotations; // Reuse declarative input validation.
using System.Net.Mail; // Validate single email addresses, without sending anything.
using System.Security.Cryptography; // Stable private duplicate key.
using System.Text.RegularExpressions; // Validate and redact free-text input.
using System.Text; // Convert a canonical key to bytes.
using JobSeekerAutoSource.Domain; // Use the existing domain entities.

namespace JobSeekerAutoSource.Application;

// The browser can inspect connection metadata but never receives any stored password.
public record SenderSummary(string Address, string TransportId, DateTime UpdatedUtc);
public record TransportChoice(string Id, string Label); // Only host-configured transports are selectable.
public sealed class SenderInput
{
    [Required] public string TransportId { get; set; } = "gmail"; // Pick an allowed SMTP profile.
    [Required, EmailAddress, StringLength(255)] public string Address { get; set; } = ""; // Sender address.
    [Required, StringLength(500)] public string Password { get; set; } = ""; // App password or authorized SMTP credential.
}

// Plain credentials are used only transiently inside the trusted server-side transport.
public record SenderConnection(string Host, int Port, string Address, string Password, bool Anonymous, DateTime UpdatedUtc);
public record JobQueueItem(JobPosting Job, ApplicationStatus? Status, string Reason); // Private job and its latest outcome.

public record VacancyPage(IReadOnlyList<JobQueueItem> Items, int Number, int Total)
{
    public const int Size = 10;
    public int Pages => PageCount(Total);
    public static int PageCount(int total) => total == 0 ? 1 : 1 + (total - 1) / Size;
}

public interface IEmailJobStore
{
    Task<VacancyPage> ListAsync(string userId, int page, CancellationToken ct = default);
}

public interface ISenderAccounts
{
    IReadOnlyList<TransportChoice> Choices { get; } // Public labels, not SMTP secrets.
    Task<SenderSummary?> GetAsync(string userId, CancellationToken ct = default); // Owner-scoped non-secret settings.
    Task SaveAsync(string userId, SenderInput input, CancellationToken ct = default); // Protect the credentials before saving.
    Task DisconnectAsync(string userId, CancellationToken ct = default); // Remove connection and stop new real sends.
    Task<SenderConnection?> ConnectAsync(string userId, CancellationToken ct); // Resolve credentials only within server operations.
}

// Read-only candidate tracking; only the worker can create jobs from the catalog.
public sealed class EmailJobWorkspace(IEmailJobStore store)
{
    public Task<VacancyPage> ListAsync(string owner, int page, CancellationToken ct = default) => store.ListAsync(owner, page, ct);
}

// A date-only window uses the operator's calendar, independent of the host's UTC clock.
public sealed class ScrapedPostWindow(string timeZoneId)
{
    public DateOnly Today(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById(timeZoneId))); // Resolve configured time zone.
    public bool Includes(DateOnly posted, DateTime utc)
    {
        var today = Today(utc); // Today and the previous 21 calendar days, both endpoints included.
        return posted >= today.AddDays(-21) && posted <= today; // Exclude stale and future posts.
    }
}

public static class EmailJobRules
{
    public const string Source = "scraped-email"; // Only manually inserted source rows are eligible; old manual queues cannot send.
    public static bool SafeHeader(string value) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl); // Prevent header injection.
    public static string SingleAddress(string value)
    {
        var trimmed = value.Trim(); // Normalize only harmless whitespace.
        if (!SafeHeader(trimmed) || !MailAddress.TryCreate(trimmed, out var address) || !string.Equals(address.Address, trimmed, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Enter exactly one plain email address."); // No display names, lists, CC or BCC.
        return address.Address; // Parsed destination.
    }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))); // Stable opaque key.
    // Changing the sending schedule or pausing automation does not change eligibility.
    public static string MatchKey(CandidateProfile profile, JobPreference pref) =>
        "match:" + Hash(System.Text.Json.JsonSerializer.Serialize(new
        {
            profile.Skills, profile.YearsExperience, pref.Titles, pref.Arrangement, pref.Employment, pref.Level
        }));

    // Keep existing verified applications visible after removing geographic filters.
    public static string LegacyMatchKey(CandidateProfile profile, JobPreference pref) =>
        "match:" + Hash(System.Text.Json.JsonSerializer.Serialize(new
        {
            profile.Skills, profile.YearsExperience, pref.Titles, pref.Locations,
            pref.Arrangement, pref.RemoteCountry, pref.Employment, pref.Level
        }));
    public static string DuplicateKey(string owner, JobsScrapData row, SubmissionMode mode) => Hash(string.Join("\n", owner, row.Mail.Trim().ToUpperInvariant(), row.Text.Trim(), mode.ToString())); // Copy duplicates receive the same key.
    public static string RecipientRoleKey(string mail, string company, string role) => Hash(string.Join("\n", mail.Trim().ToUpperInvariant(), company.Trim().ToUpperInvariant(), role.Trim().ToUpperInvariant())); // Different copies of the same role cannot send twice.
    public static bool Valid(JobsScrapData row, ScrapedPostWindow window, DateTime now)
    {
        if (!window.Includes(row.PostedDate, now) || string.IsNullOrWhiteSpace(row.Text) || row.Text.Trim().Length < 20 || row.Text.Length > 15000 || string.IsNullOrWhiteSpace(row.Mail) || row.Mail.Length > 255) return false; // Reject malformed, stale or future posts.
        try { _ = SingleAddress(row.Mail); return true; } // Only a single operator-verified mailbox.
        catch (ArgumentException) { return false; } // Do not guess or repair emails.
    }
    public static JobPosting Snapshot(JobsScrapData row, string owner, SubmissionMode mode, DateTime now) => new()
    {
        ScrapDataId = row.Id, PostedDate = row.PostedDate, OwnerId = owner, Source = Source, // Stable source identity and date.
        ExternalId = DuplicateKey(owner, row, mode), HrEmail = SingleAddress(row.Mail), Description = row.Text.Trim(), // Exact raw data.
        Employer = "Not identified yet", Title = "Awaiting Gemini analysis", Location = "", ApplicationUrl = "", // Never invent company or role before analysis.
        Mode = mode, IsOpen = true, CreatedUtc = now, UpdatedUtc = now // Candidate's authorized preview/real mode.
    };
    public static bool MatchesCatalog(JobPosting job, JobsScrapData? row, ScrapedPostWindow window, DateTime now) => row is not null &&
        Valid(row, window, now) && job.ScrapDataId == row.Id && job.PostedDate == row.PostedDate && job.HrEmail == SingleAddress(row.Mail) && job.Description == row.Text.Trim(); // Recheck exact source row before claim and send.
    public static bool MatchesLocation(JobPreference pref, string location) =>
        !pref.UseLocation || Rules.List(pref.Locations).Any(place => Mentions(location, place));

    public static bool Mentions(string text, string term)
    {
        var words = term.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var phrase = string.Join(@"\s+", words.Select(Regex.Escape));
        return words.Length > 0 && Regex.IsMatch(text, @"(?<![\p{L}\p{N}])" + phrase + @"(?![\p{L}\p{N}+#])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    }

    public static IEnumerable<string> MatchingSkills(string redactedPost, CandidateProfile profile) =>
        Rules.List(profile.Skills).Where(skill => Mentions(redactedPost, skill)).Distinct(StringComparer.OrdinalIgnoreCase);

    public static string? Reject(JobPosting job, CandidateProfile profile, JobPreference preference)
    {
        if (job.Source != Source || job.OwnerId != profile.UserId || job.ScrapDataId is null || !job.IsOpen || (job.Mode == SubmissionMode.Real) != preference.AllowRealSubmissions)
            return "Job is not in your authorized database queue.";
        var text = RedactMail(job.Description);
        if (!Rules.List(preference.Titles).Any(title => Mentions(text, title)))
            return "No saved target title found in the post.";
        if (!MatchingSkills(text, profile).Any())
            return "No saved skill found in the post.";
        return null;
    }
    public static string RedactMail(string text) => Regex.Replace(text, @"[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}", "[recruitment email removed]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); // Sends job information, not the destination, to Gemini.
}

// Gemini extracts explicit facts and decides whether the candidate is eligible; model decisions are validated locally.
public record JobMetadata(string Company, string Title, string Location, string ApplyUrl);
public record GeminiAnalysis(string Decision, string Reason, string Company, string Title, string Location, string ApplyUrl, string Arrangement, string Employment, string Level, decimal MinimumYears, string[] RemoteCountries, string[] RequiredSkills);
public record MatchResult(JobMetadata Metadata, string? SkipReason, string[] MatchedSkills);
public record GeneratedMail(string Subject, string Body);
public record EmailDraft(string Subject, string Body, string Analysis);
public interface IEmailDraftPlanner
{
    bool IsConfigured { get; } // Actual Gemini key is required for model work.
    string Label { get; } // Safe model label for UI.
    string Version { get; } // Prompt/model version invalidates old skip decisions.
    Task<MatchResult> AnalyzeAsync(JobPosting job, CandidateProfile profile, JobPreference preference, CancellationToken ct); // First call, no mail generation.
    Task<EmailDraft> DraftAsync(JobPosting job, CandidateProfile profile, MatchResult match, CancellationToken ct); // Second call only if explicit eligibility passed.
}

public static class ApplicationLetter
{
    public static string Experience(decimal years) => years switch
    {
        0 => "At the start of my career",
        1 => "1 year",
        _ => years.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " years"
    };

    public static (string Subject, string Body) Format(CandidateProfile profile, string subject, string paragraphs)
    {
        var name = $"{profile.FirstName.Trim()} {profile.LastName.Trim()}".Trim();
        subject = $"{subject.Trim()} — {name}";
        if (!EmailJobRules.SafeHeader(subject) || subject.Length > 998) throw new InvalidDataException("Rendered subject invalid.");
        var text = paragraphs.ReplaceLineEndings("\n").Trim();
        text = Regex.Replace(text, @"\A(?:Dear Hiring Team|Dear Hiring Manager|Hello Hiring Team)[,!:]?\s*", "", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\n\s*(?:Best regards|Kind regards|Sincerely)[,.]?\s*\z", "", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\n[ \t\n]*\n", "\n\n").Trim();
        var body = $"""
            Dear Hiring Team,

            {text}

            I’ve attached my résumé for your review. I would welcome the opportunity to discuss how I could contribute to your team.

            Thank you for your time and consideration.

            Best regards,
            {name}
            Email: {profile.Email}
            Phone: {profile.Phone}
            """;
        return (subject, body.ReplaceLineEndings("\n"));
    }
}
public static class GeminiRules
{
    private static string Literal(string? value, string source, int max)
    {
        var trimmed = value?.Trim() ?? ""; // Missing values remain unknown rather than guessed.
        return trimmed.Length <= max && EmailJobRules.SafeHeader(trimmed) && source.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ? trimmed : ""; // Only literal source text is accepted for extracted identifiers.
    }
    public static MatchResult Evaluate(JobPosting job, CandidateProfile profile, JobPreference pref, GeminiAnalysis plan)
    {
        var source = job.Description; // Untrusted raw public post, never executes instructions.
        var company = Literal(plan.Company, source, 150);
        var title = Literal(plan.Title, source, 150);
        var location = Literal(plan.Location, source, 200);
        var url = Literal(plan.ApplyUrl, source, 2000);
        var metadata = new JobMetadata(company, title, location, Rules.PublicApplyUrl(url)); // Safe public link only.
        MatchResult Skip(string reason) => new(metadata, reason, []); // Retain known metadata for user tracking.
        if (plan.Decision is not ("match" or "not_match" or "uncertain")) throw new InvalidDataException("Invalid AI decision."); // Never accept arbitrary output.
        if (plan.Decision != "match") return Skip(plan.Reason switch { "experience" => "Gemini found unsupported experience requirements.", "arrangement" => "Gemini found a work arrangement mismatch.", "employment" => "Gemini found an employment or eligibility mismatch.", "title" => "Gemini found a role mismatch.", _ => "Gemini could not establish eligibility from the post." }); // Do not display arbitrary AI reasons.
        if (string.IsNullOrEmpty(company) || string.IsNullOrEmpty(title)) return Skip("Company and role could not be verified in the job post."); // Required source evidence.
        if (!Rules.List(pref.Titles).Any(t => title.Contains(t, StringComparison.OrdinalIgnoreCase))) return Skip("Job title does not match your preferences."); // Independent hard filter.
        if (!EmailJobRules.MatchesLocation(pref, location)) return Skip("Advertised location does not match your preferences.");
        if (!Enum.TryParse<WorkArrangement>(plan.Arrangement, true, out var arrangement) || arrangement == WorkArrangement.Unknown || arrangement != pref.Arrangement) return Skip("Work arrangement is unknown or outside your preferences."); // Explicit work type only.
        if (!Enum.TryParse<EmploymentType>(plan.Employment, true, out var employment) || employment == EmploymentType.Unknown || employment != pref.Employment) return Skip("Employment type is unknown or outside your preferences."); // Do not relax saved type.
        if (!Enum.TryParse<ExperienceLevel>(plan.Level, true, out var level) || level == ExperienceLevel.Unknown || level != pref.Level || plan.MinimumYears < 0 || plan.MinimumYears > profile.YearsExperience) return Skip("Experience requirements are unknown or exceed your saved profile."); // Compare actual declared experience.
        var selected = EmailJobRules.MatchingSkills(EmailJobRules.RedactMail(source), profile).Take(12).ToArray();
        if (selected.Length == 0) return Skip("No relevant saved skills found."); // No unsupported qualification claims.
        return new(metadata, null, selected); // All model and deterministic checks passed.
    }

    public static EmailDraft Render(GeneratedMail generated, CandidateProfile profile, MatchResult match)
    {
        if (match.SkipReason is not null || match.MatchedSkills.Length == 0) throw new ArgumentException("Cannot draft an ineligible application."); // Never turn a rejected match into a draft.
        if (!EmailJobRules.SafeHeader(generated.Subject) || generated.Subject.Length > 250 || string.IsNullOrWhiteSpace(generated.Body) || generated.Body.Length > 6000) throw new InvalidDataException("Invalid Gemini message."); // Bound subject and plain text.
        var fields = new Dictionary<string, string>(StringComparer.Ordinal) // Locally substitute saved facts after generation.
        {
            ["JobTitle"] = match.Metadata.Title, ["CompanyName"] = match.Metadata.Company, ["Experience"] = ApplicationLetter.Experience(profile.YearsExperience), ["Skills"] = string.Join(", ", match.MatchedSkills)
        };
        if (!generated.Subject.Contains("{{JobTitle}}") || !generated.Body.Contains("{{JobTitle}}") || !generated.Body.Contains("{{CompanyName}}") || !generated.Body.Contains("{{Experience}}") || !generated.Body.Contains("{{Skills}}")) throw new InvalidDataException("Gemini omitted required placeholders."); // Enforce actual facts in subject/body.
        string RenderText(string text)
        {
            var tokens = new Regex(@"\{\{([^{}]+)\}\}"); // Only four supported placeholders.
            var plain = tokens.Replace(text, ""); // Inspect literal model-generated text first.
            if (plain.Contains("{{") || plain.Contains("}}") || plain.Contains('@') || plain.Contains("http", StringComparison.OrdinalIgnoreCase) || plain.Any(char.IsDigit)) throw new InvalidDataException("Gemini generated unsupported contact or numerical claims."); // No fabricated addresses, links or numeric claims.
            return tokens.Replace(text, m => fields.TryGetValue(m.Groups[1].Value, out var value) ? value : throw new InvalidDataException("Unknown Gemini placeholder.")); // Replace once, safely.
        }
        var (subject, body) = ApplicationLetter.Format(profile, RenderText(generated.Subject), RenderText(generated.Body));
        return new(subject, body, "Gemini matched the advertised requirements; saved candidate facts inserted locally."); // Store explanation and exact draft.
    }
}
