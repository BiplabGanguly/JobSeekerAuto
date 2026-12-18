using JobSeekerAutoSource.Application;
using JobSeekerAutoSource.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobSeekerAutoSource.Infrastructure;

public sealed class EmailJobStore(IDbContextFactory<JobDbContext> factory, ScrapedPostWindow window) : IEmailJobStore
{
    public async Task<VacancyPage> ListAsync(string userId, int page, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var profile = await db.Profiles.FindAsync([userId], ct);
        var pref = await db.Preferences.FindAsync([userId], ct);
        if (profile is null || pref is null) return new([], 1, 0);

        var key = EmailJobRules.MatchKey(profile, pref);
        var legacyKey = EmailJobRules.LegacyMatchKey(profile, pref);
        var today = window.Today(DateTime.UtcNow);
        var cutoff = today.AddDays(-21);
        // Older verified attempts have no match key. Trust them only while their inputs are unchanged.
        var matches = from a in db.Applications.AsNoTracking()
                      join row in db.JobsScrapData on a.Job.ScrapDataId equals row.Id
                      where a.UserId == userId && a.Job.OwnerId == userId
                         && a.Job.Source == EmailJobRules.Source && a.Job.IsOpen
                         && a.ReservedUtc != null && a.Status != ApplicationStatus.Skipped
                         && (a.AnalysisKey == key || a.AnalysisKey == legacyKey || (a.AnalysisKey == "" && a.RecipientRoleKey != null
                             && a.ReservedUtc >= profile.UpdatedUtc && a.ReservedUtc >= pref.UpdatedUtc))
                         && row.PostedDate >= cutoff && row.PostedDate <= today
                         && row.PostedDate == a.Job.PostedDate && row.Text.Trim() == a.Job.Description
                         && row.Mail.Trim() == a.Job.HrEmail
                      select a;
        if (pref.UseLocation)
        {
            var locations = await matches.Select(a => a.Job.Location).Distinct().ToListAsync(ct);
            var allowed = locations.Where(location => EmailJobRules.MatchesLocation(pref, location)).ToArray();
            matches = matches.Where(a => allowed.Contains(a.Job.Location));
        }
        var total = await matches.CountAsync(ct);
        page = Math.Clamp(page, 1, VacancyPage.PageCount(total));
        var items = await matches.OrderByDescending(a => a.Job.PostedDate).ThenByDescending(a => a.Id)
            .Skip((page - 1) * VacancyPage.Size).Take(VacancyPage.Size)
            .Select(a => new JobQueueItem(a.Job, a.Status, a.Reason)).ToListAsync(ct);
        return new(items, page, total);
    }
}
