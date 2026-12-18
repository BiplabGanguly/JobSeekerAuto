using JobSeekerAutoSource.Domain; // Use persisted outcomes and snapshots.

namespace JobSeekerAutoSource.Application;

public record DailyMailCount(DateOnly Date, int Sent); // One local-day actual sent count.
public record HistoryPage(IReadOnlyList<ApplicationRecord> Items, int Number, int Total, string Zone, IReadOnlyList<DailyMailCount> Days)
{
    public const int Size = 10;
    public int Pages => PageCount(Total);
    public static int PageCount(int count) => count == 0 ? 1 : (count - 1) / Size + 1;
}

public static class ApplicationTracking
{
    public static string MailStatus(ApplicationRecord a) => a switch
    {
        _ when Sent(a) => "Email sent",
        { Mode: SubmissionMode.Simulated, Status: ApplicationStatus.Submitted } => "Preview only · Not sent",
        { Mode: SubmissionMode.Simulated } => "Not sent",
        { Status: ApplicationStatus.NeedsAttention or ApplicationStatus.Submitted } => "Delivery unconfirmed",
        { Status: ApplicationStatus.Submitting } => "Sending",
        { Status: ApplicationStatus.Failed } => "Send failed",
        _ => "Not sent"
    };

    public static string Company(ApplicationRecord a) => string.IsNullOrWhiteSpace(a.EmailCompany) ? a.Job.Employer : a.EmailCompany; // Exact attempted company when available.
    public static string Role(ApplicationRecord a) => string.IsNullOrWhiteSpace(a.EmailRole) ? a.Job.Title : a.EmailRole; // Exact attempted role.
    public static string Recipient(ApplicationRecord a) => string.IsNullOrWhiteSpace(a.RecruiterEmail) ? a.Job.HrEmail : a.RecruiterEmail; // Prefer immutable SMTP destination, not current catalog.
    public static bool Sent(ApplicationRecord a) => a.Mode == SubmissionMode.Real && a.Status == ApplicationStatus.Submitted && a.SentUtc.HasValue; // Candidate notifications and simulations are not HR sends.

    public static IReadOnlyList<DailyMailCount> DailyTotals(IEnumerable<DateTime> accepted, string zoneId, DateTime now)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId); // Use the candidate's own day boundaries.
        DateOnly LocalDate(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone)); // SQL Server dates are UTC even when deserialized as Unspecified.
        var grouped = accepted.GroupBy(LocalDate).ToDictionary(g => g.Key, g => g.Count());
        var today = LocalDate(now); // Include recent zero-send days for a clear daily report.
        for (var i = 0; i < 7; i++) grouped.TryAdd(today.AddDays(-i), 0); // Show the last week even when no messages were sent.
        return grouped.OrderByDescending(p => p.Key).Select(p => new DailyMailCount(p.Key, p.Value)).ToList(); // Preserve older dates with recorded sent emails.
    }
}
