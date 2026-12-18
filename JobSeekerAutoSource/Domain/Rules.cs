namespace JobSeekerAutoSource.Domain;

// Pure business helpers have no database or UI dependencies.
public static class Rules
{
    public static TimeSpan MailInterval(int limit) => limit is >= 1 and <= 10
        ? TimeSpan.FromTicks((TimeSpan.TicksPerDay + limit - 1) / limit)
        : throw new ArgumentOutOfRangeException(nameof(limit));

    // Only public HTTP(S) links are displayed; do not allow script, file, or credential-bearing URLs.
    public static string PublicApplyUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var url) &&
        (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp) && string.IsNullOrEmpty(url.UserInfo) ? url.AbsoluteUri : "";
    // Turn human-readable comma-separated lists into normalized entries.
    public static string[] List(string value) => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    // Compare an explicitly selected value without case sensitivity.
    public static bool Contains(string csv, string value) => List(csv).Contains(value.Trim(), StringComparer.OrdinalIgnoreCase);

    // Require an actual saved key and an actual answer; never guess answers.
    public static Dictionary<string, string> Answers(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal); // Exact keys keep unrelated questions separate.
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) // Read one answer at a time.
        {
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries); // Preserve equals signs inside an answer.
            if (pair.Length != 2 || pair.Any(string.IsNullOrWhiteSpace) || !result.TryAdd(pair[0], pair[1])) // Reject ambiguous input.
                throw new ArgumentException("Use unique key=value answers, one per line.");
        }
        return result; // Return only the user's explicit answers.
    }

    // Convert UTC to the configured local day, then find its UTC boundaries (including DST).
    public static (DateTime Start, DateTime End) DayBounds(DateTime utc, string zoneId)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId); // Validate and resolve the named zone.
        var day = TimeZoneInfo.ConvertTimeFromUtc(utc, zone).Date; // Local midnight.
        DateTime Boundary(DateTime local) // Resolve unusual DST transitions at midnight.
        {
            local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified); // Interpret the value in this zone, not the host zone.
            while (zone.IsInvalidTime(local)) local = local.AddMinutes(1); // Advance to the first valid instant.
            if (zone.IsAmbiguousTime(local)) return new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).UtcDateTime; // Earliest midnight.
            return TimeZoneInfo.ConvertTimeToUtc(local, zone); // Convert a normal midnight.
        }
        return (Boundary(day), Boundary(day.AddDays(1))); // Half-open interval prevents double counting.
    }
}
