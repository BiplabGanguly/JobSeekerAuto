using System.Net; // Synthetic HTTP response.
using System.Text; // Test message bytes.
using System.Text.Json; // Fake Gemini response envelope.
using JobSeekerAutoSource.Application; // Real rules and workflow.
using JobSeekerAutoSource.Domain; // Synthetic candidate/post entities.
using Microsoft.AspNetCore.DataProtection; // Protected test connection.
using Microsoft.AspNetCore.Identity; // Synthetic Identity user.
using Microsoft.Data.SqlClient; // Isolated test database connection.
using Microsoft.EntityFrameworkCore; // Real SQL Server EF provider.
using Microsoft.Extensions.Logging.Abstractions; // No external log service.

namespace JobSeekerAutoSource.Infrastructure.Verification;

// This harness never calls a live Gemini service or external SMTP server.
public static class EmailAgentChecks
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException("Verification failed: " + message); // Fail test process.
        Console.WriteLine("PASS: " + message); // No real personal data.
    }

    private static CandidateProfile Profile() => new() { UserId = "fixture-owner", FirstName = "Synthetic", LastName = "Candidate", Email = "candidate@example.test", Phone = "0000000000", Skills = "C#, SQL, ASP.NET Core", YearsExperience = 2 }; // Known sample facts.
    private static JobPreference Pref(bool real = false) => new() { UserId = "fixture-owner", Titles = ".NET Developer", Locations = "Kolkata", AutoApplyEnabled = true, AllowRealSubmissions = real, DailyLimit = 1 }; // User consent only for isolated test.
    private static JobsScrapData Post(DateOnly date, string company = "Fixture Company", string location = "Kolkata", string mail = "hr@example.test") => new() { Id = 1, PostedDate = date, Mail = mail, Text = $"{company} is hiring a Junior .NET Developer in {location}. FullTime, OnSite. Requires C# and SQL, 2 years of experience. Please apply by email: {mail}. https://example.test/jobs/1" }; // Synthetic source data.

    public static async Task RunAsync(int? smtpPort)
    {
        const string internalSql = "Server=db123.databaseasp.net;Database=db123;User Id=fixture;Password=\"a;b\";Encrypt=False;MultipleActiveResultSets=True";
        var remote = new SqlConnectionStringBuilder(SqlServerConnection.ForDevelopment(internalSql));
        Check(remote.DataSource == "db123.public.databaseasp.net" && remote.Encrypt == SqlConnectionEncryptOption.Mandatory &&
            !remote.TrustServerCertificate && remote.InitialCatalog == "db123" && remote.UserID == "fixture" &&
            remote.Password == "a;b" && remote.MultipleActiveResultSets, "Development uses the encrypted public route to the same MonsterASP database");
        const string customSql = "Server=localhost,1433;Database=fixture;Integrated Security=True";
        Check(SqlServerConnection.ForDevelopment(customSql) == customSql &&
            SqlServerConnection.ForDevelopment(remote.ConnectionString) == remote.ConnectionString, "Explicit SQL Server endpoints are preserved");
        var profile = Profile(); var pref = Pref(); // Test candidate and preferences.
        var window = new ScrapedPostWindow("Asia/Kolkata"); // Actual production date rules.
        var now = DateTime.UtcNow; var today = window.Today(now); // Operator-local date.
        Check(window.Includes(today, now) && window.Includes(today.AddDays(-21), now) && !window.Includes(today.AddDays(-22), now) && !window.Includes(today.AddDays(1), now), "Inclusive 21-day window excludes stale and future posts");
        var post = Post(today); var job = EmailJobRules.Snapshot(post, profile.UserId, SubmissionMode.Simulated, now); // Exact source snapshot.
        Check(EmailJobRules.MatchesCatalog(job, post, window, now) && !EmailJobRules.MatchesCatalog(job, Post(today.AddDays(-22)), window, now), "Live source date and content rechecked");
        Check(Rules.MailInterval(10) == TimeSpan.FromMinutes(144) && Rules.MailInterval(1) == TimeSpan.FromDays(1), "Ten emails are spaced by 144 minutes and one by 24 hours");
        Check(EmailJobRules.Reject(job, profile, pref) is null, "Saved title and skill pass local screening");
        var unrelated = Profile();
        unrelated.Skills = "Java, Python";
        Check(EmailJobRules.Reject(job, unrelated, pref) != null && !EmailJobRules.Mentions("JavaScript", "Java"), "Unrelated skills fail before Gemini");
        var differentRole = Pref();
        differentRole.Titles = "Data Scientist";
        Check(EmailJobRules.Reject(job, profile, differentRole) != null, "Unrelated title fails before Gemini");
        using var fixture = new GeminiFixture(); // All API calls intercepted in-process.
        using var http = new HttpClient(fixture); // No remote credentials or network.
        var planner = new GeminiDraftPlanner(http, new GeminiOptions { Model = "gemini-3.1-flash-lite", ApiKey = "synthetic-key" }, new GeminiPrompt(Path.Combine(Directory.GetCurrentDirectory(), "prompt.txt"))); // Actual request construction and parsing.
        var match = await planner.AnalyzeAsync(job, profile, pref, CancellationToken.None); // First call.
        Check(match.SkipReason is null && match.Metadata.Company == "Fixture Company" && match.Metadata.Title == ".NET Developer" && match.Metadata.Location == "Kolkata", "Gemini extracts exact source metadata and matching evidence");
        var draft = await planner.DraftAsync(job, profile, match, CancellationToken.None); // Only after match.
        Check(draft.Subject.Contains(".NET Developer") && draft.Body.Contains("Fixture Company") && draft.Body.Contains("C#, SQL") && draft.Body.Contains(profile.Email) && draft.Body.Contains(profile.Phone) && draft.Body.Contains("2 years"), "Gemini-generated wording renders exact profile details locally");
        Check(draft.Subject == "Application for .NET Developer — Synthetic Candidate" &&
            draft.Body.StartsWith("Dear Hiring Team,\n\n") && draft.Body.Contains("2 years of professional experience") &&
            draft.Body.Contains("attached my résumé") && draft.Body.EndsWith("Best regards,\nSynthetic Candidate\nEmail: candidate@example.test\nPhone: 0000000000"),
            "Professional subject, greeting, attachment note and signature");
        var testProfile = Profile();
        testProfile.YearsExperience = 1;
        var testLetter = TestEmailService.Compose(testProfile, pref);
        Check(testLetter.Subject.StartsWith("[TEST]") && testLetter.Body.Contains("1 year of professional experience") &&
            testLetter.Body.Contains("not an actual job application"), "Test email uses the shared letter format and disclaimer");
        var mismatch = EmailJobRules.Snapshot(Post(today, location: "Mumbai"), profile.UserId, SubmissionMode.Simulated, now); // Same role in a different city.
        var otherCity = await planner.AnalyzeAsync(mismatch, profile, pref, CancellationToken.None);
        Check(otherCity.SkipReason is null && otherCity.Metadata.Location == "Mumbai", "Different city is displayed without rejecting the job");
        var filtered = Pref();
        filtered.UseLocation = true;
        Check((await planner.AnalyzeAsync(mismatch, profile, filtered, CancellationToken.None)).SkipReason is not null, "Location filter blocks a different city before drafting");
        filtered.Locations = "Kolkata, mumbai";
        Check((await planner.AnalyzeAsync(mismatch, profile, filtered, CancellationToken.None)).SkipReason is null, "Any preferred city matches regardless of case");
        Check(!EmailJobRules.MatchesLocation(filtered, "") && !EmailJobRules.MatchesLocation(filtered, "Mumbaikar"), "Missing and partial locations fail the filter");
        var hybrid = Pref();
        hybrid.Arrangement = WorkArrangement.Hybrid;
        Check((await planner.AnalyzeAsync(mismatch, profile, hybrid, CancellationToken.None)).SkipReason is not null && fixture.Drafts == 1, "Work mode still filters mismatches");
        var partialProfile = Profile();
        partialProfile.Skills = "C#, Python";
        var partialMatch = await planner.AnalyzeAsync(job, partialProfile, pref, CancellationToken.None);
        Check(EmailJobRules.Reject(job, partialProfile, pref) is null && partialMatch.SkipReason is null &&
            partialMatch.MatchedSkills.SequenceEqual(["C#"]), "One saved skill passes even when the second required skill is missing");
        var partialDraft = await planner.DraftAsync(job, partialProfile, partialMatch, CancellationToken.None);
        Check(partialDraft.Body.Contains("C#") && !partialDraft.Body.Contains("SQL") && !partialDraft.Body.Contains("Python"),
            "Draft lists only saved skills mentioned in the post");
        Check((await planner.AnalyzeAsync(job, unrelated, pref, CancellationToken.None)).SkipReason is not null,
            "Zero matching skills fail even when the simulated Gemini decision is match");
        try { _ = GeminiRules.Render(new GeneratedMail("Role {{JobTitle}}\r\nBcc: evil@example.test", "Hi"), profile, match); throw new InvalidOperationException("Header accepted"); }
        catch (InvalidDataException) { Check(true, "Invalid generated header is rejected"); } // No arbitrary additional recipients.
        Check(!EmailJobRules.Valid(Post(today, mail: "one@example.test,two@example.test"), window, now), "Malformed multiple recipients rejected");
        var config = Environment.GetEnvironmentVariable("JOBSEEKER_VERIFY_SQL"); // Optional disposable SQL Server test connection, not production.
        if (!string.IsNullOrWhiteSpace(config)) await VerifySqlAsync(config, window, planner, smtpPort); // Real database migrations and worker workflow when an engine is available.
        else
        {
            var opts = new DbContextOptionsBuilder<JobDbContext>().UseSqlServer("Server=localhost;Database=JobSeekerVerify;Trusted_Connection=True;TrustServerCertificate=True").Options; // Compile SQL Server schema without connecting.
            await using var db = new JobDbContext(opts); // Actual production model.
            var ddl = db.Database.GenerateCreateScript(); // Generate SQL Server, not SQLite, DDL.
            Check(ddl.Contains("CREATE TABLE [JobsScrapData]") && ddl.Contains("[posted_date] date") && ddl.Contains("CK_Preferences_DailyLimit"), "SQL Server schema includes exact source table/date and daily limit check");
            Console.WriteLine("INFO: SQL Server runtime checks require JOBSEEKER_VERIFY_SQL; no engine connection configured."); // Honest limitation.
            if (smtpPort.HasValue)
            {
                var path = Path.Combine(Path.GetTempPath(), "jobseeker-" + Guid.NewGuid().ToString("N") + ".pdf"); // Disposable synthetic PDF.
                try
                {
                    await File.WriteAllTextAsync(path, "%PDF-1.4\nSYNTHETIC RESUME\n%%EOF"); // Not a real resume.
                    var smtp = new SmtpEmailTransport(); var sender = new SenderConnection("localhost", smtpPort.Value, profile.Email, "synthetic-password", false, now); // Fixed localhost only.
                    await smtp.SendAsync(sender, job.HrEmail, draft.Subject, draft.Body, path, CancellationToken.None); // Real local STARTTLS and attachment.
                    await smtp.SendAsync(sender, profile.Email, "Application outcome", "Fixture Company; hr@example.test; https://example.test/jobs/1; HR receipt not confirmed", null, CancellationToken.None); // Independent local notification.
                    Check(true, "Template-rendered Gemini email and résumé accepted by local SMTP fixture"); // Network stays local.
                }
                finally { File.Delete(path); } // Clean test fixture.
            }
        }
        Console.WriteLine("All available Gemini and email checks passed; no live API or external mail used."); // Scope.
    }

    private static async Task VerifySqlAsync(string connection, ScrapedPostWindow window, IEmailDraftPlanner planner, int? port)
    {
        var cs = new SqlConnectionStringBuilder(connection) { InitialCatalog = "JobSeekerVerify_" + Guid.NewGuid().ToString("N") }; // Always create a new named disposable database.
        var factory = new TestFactory(new DbContextOptionsBuilder<JobDbContext>().UseSqlServer(cs.ConnectionString).Options); // Real SQL Server migrations.
        var folder = Path.Combine(Path.GetTempPath(), "jobseeker-fixture-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder); // Synthetic storage.
        try
        {
            var profile = Profile(); var pref = Pref(); var resume = new FixtureResume(folder); profile.ResumeFile = "fixture.pdf"; // Synthetic setup.
            var today = window.Today(DateTime.UtcNow); // Same date query as production.
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync(); // Apply actual SQL Server Code First migration.
                db.Users.AddRange(new IdentityUser { Id = profile.UserId, UserName = "owner@example.test", Email = "owner@example.test" }, new IdentityUser { Id = "other", UserName = "other@example.test", Email = "other@example.test" }); // Synthetic owners.
                db.Profiles.Add(profile); db.Preferences.Add(pref); // Enabled preview and quota one.
                foreach (var data in new[] { Post(today), Post(today, location: "Mumbai", company: "Mismatch Company"), Post(today.AddDays(-21), company: "Second Company"), Post(today.AddDays(-22), company: "Old Company"), Post(today.AddDays(1), company: "Future Company"), Post(today, mail: "bad"), Post(today) }) { data.Id = 0; db.JobsScrapData.Add(data); } // SQL Server assigns identities; duplicate included.
                await db.SaveChangesAsync(); // Commit fixture catalog and user.
            }
            var keys = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(folder, "keys"))); // Local test key ring.
            var senders = new SenderAccounts(factory, keys, new[] { new SmtpProfile { Id = "fixture", Label = "Local test", Host = "localhost", Port = port ?? 587 } }); // Local-only connection.
            var workspace = new WorkspaceStore(factory, resume); var store = new AutomationStore(factory, resume, window); // Actual stores.
            var smtp = new SmtpEmailTransport(); var provider = new EmailApplicationProvider(planner, senders, workspace, smtp); // Actual provider, fake Gemini HTTP.
            var cycle = new AutomationCycle(store, workspace, provider, resume, NullLogger<AutomationCycle>.Instance); // Real cycle.
            await cycle.RunAsync(CancellationToken.None); await cycle.RunAsync(CancellationToken.None); // Two worker cycles.
            await using var audit = factory.CreateDbContext();
            var results = await audit.Applications.AsNoTracking().Include(a => a.Job).ToListAsync();
            Check(results.Count == 3 && results.Count(r => r.Status == ApplicationStatus.Submitted) == 1 && results.Count(r => r.ReservedUtc != null) == 1, "SQL Server worker imports recent valid posts, deduplicates, submits one preview and enforces daily cap");
            Check(results.All(r => r.Job.ScrapDataId.HasValue) && results.Any(r => r.Job.Employer == "Fixture Company" && r.RecruiterEmail == "hr@example.test"), "Company and recipient tracked in SQL Server");
            Check((await workspace.HistoryAsync("other")).Total == 0, "Other owner cannot view application history");
            var history = await workspace.HistoryAsync(profile.UserId);
            Check(history.Total == 1 && ApplicationTracking.MailStatus(history.Items.Single()).Contains("Not sent"),
                "Preview is visible as unsent, quota-only rows are hidden");
            var waiting = await audit.Applications.FirstAsync(a => a.Status == ApplicationStatus.Pending);
            waiting.Status = ApplicationStatus.Skipped;
            waiting.Reason = "No saved skill found in the post.";
            await audit.SaveChangesAsync();
            Check((await workspace.HistoryAsync(profile.UserId)).Total == 1, "Local skips stay out of history");
            waiting.AnalysisKey = "gemini:test";
            waiting.Reason = "Eligibility unclear.";
            await audit.SaveChangesAsync();
            Check((await workspace.HistoryAsync(profile.UserId, status: "Skipped")).Total == 1, "Gemini skips appear in history");
            var vacancies = new EmailJobStore(factory, window);
            var first = await vacancies.ListAsync(profile.UserId, 1);
            Check(first.Total == 1 && first.Items.Single().Status == ApplicationStatus.Submitted,
                "Only the verified match appears, excluding unreviewed and skipped vacancies");
            Check((await vacancies.ListAsync("other", 1)).Total == 0, "Other account cannot view the matches");
            await using (var timing = factory.CreateDbContext())
            {
                var attempt = await timing.Applications.SingleAsync(a => a.ReservedUtc != null);
                var real = Pref(true);
                real.DailyLimit = 10;
                Check(await store.HasRoomAsync(profile.UserId, real, CancellationToken.None), "Preview does not start HR spacing");
                attempt.Mode = SubmissionMode.Real;
                attempt.SentUtc = DateTime.UtcNow.AddMinutes(-143);
                attempt.ReservedUtc = attempt.SentUtc.Value.AddMinutes(-2);
                await timing.SaveChangesAsync();
                Check(!await store.HasRoomAsync(profile.UserId, real, CancellationToken.None), "Persisted acceptance blocks a new send before 144 minutes");
                var accepted = await workspace.HistoryAsync(profile.UserId, search: "Fixture Company", status: "sent");
                Check(accepted.Total == 1 && accepted.Days.Sum(d => d.Sent) == 1 &&
                    ApplicationTracking.MailStatus(accepted.Items.Single()) == "Email sent", "Search and sent filter identify SMTP acceptance");
                attempt.Status = ApplicationStatus.NeedsAttention;
                attempt.SentUtc = null;
                await timing.SaveChangesAsync();
                Check((await workspace.HistoryAsync(profile.UserId, status: "unknown")).Total == 1 &&
                    (await workspace.HistoryAsync(profile.UserId, status: "sent")).Total == 0, "Unknown delivery is separate from sent");
                attempt.Status = ApplicationStatus.Submitted;
                attempt.SentUtc = DateTime.UtcNow.AddMinutes(-144);
                await timing.SaveChangesAsync();
                Check(await store.HasRoomAsync(profile.UserId, real, CancellationToken.None), "Next slot opens after 144 minutes");
                attempt.Mode = SubmissionMode.Simulated;
                attempt.SentUtc = null;
                attempt.ReservedUtc = DateTime.UtcNow;
                await timing.SaveChangesAsync();
            }
            await workspace.SetEnabledAsync(profile.UserId, false); await cycle.RunAsync(CancellationToken.None); // Pause new work.
            Check((await workspace.DashboardAsync(profile.UserId)).TodayPreviews == 1, "Pause preserves preview history and no actual sends");
            if (port.HasValue)
            {
                // Real delivery is isolated: test recipient example.com and localhost transport only.
                await senders.SaveAsync(profile.UserId, new SenderInput { TransportId = "fixture", Address = profile.Email, Password = "synthetic-password" }); // Protected fixture credential.
                await using (var db = factory.CreateDbContext())
                {
                    var p = await db.Preferences.SingleAsync(); p.AutoApplyEnabled = true; p.AllowRealSubmissions = true; p.DailyLimit = 2; p.UpdatedUtc = DateTime.UtcNow; // Consent, one remaining slot.
                    await db.JobsScrapData.ExecuteDeleteAsync(); // Disposable fixture DB only.
                    var row = Post(today, mail: "hr@example.com"); row.Id = 0; db.JobsScrapData.Add(row); await db.SaveChangesAsync(); // No external delivery, SMTP fixed to localhost.
                }
                await cycle.RunAsync(CancellationToken.None); await cycle.RunAsync(CancellationToken.None); // Claim only once.
                Check((await workspace.DashboardAsync(profile.UserId)).TodayRealEmails == 1, "Real local SMTP acceptance counted once");
                using var notifier = new ApplicationEmailWorker(factory, new ApplicationMailOptions(), senders, smtp, NullLogger<ApplicationEmailWorker>.Instance); // Actual outcome dispatcher.
                await notifier.StartAsync(CancellationToken.None); // Process durable notification.
                for (var i = 0; i < 40; i++) { await Task.Delay(150); await using var db = factory.CreateDbContext(); if (await db.Applications.AnyAsync(x => x.EmailStatus == ApplicationEmailStatus.Sent)) break; } // Wait for fixture mail.
                await notifier.StopAsync(CancellationToken.None); // Stop local worker.
                await using var verify = factory.CreateDbContext();
                Check(await verify.Applications.CountAsync(x => x.EmailStatus == ApplicationEmailStatus.Sent) == 1, "Independent confirmation sent to owner");
            }
            await using (var pages = factory.CreateDbContext())
            {
                var owner = await pages.Profiles.SingleAsync();
                var settings = await pages.Preferences.SingleAsync();
                var rows = Enumerable.Range(1, VacancyPage.Size).Select(i => Post(today, $"Test company {i}")).ToList();
                foreach (var row in rows) row.Id = 0;
                pages.JobsScrapData.AddRange(rows);
                await pages.SaveChangesAsync();
                foreach (var row in rows)
                {
                    var job = EmailJobRules.Snapshot(row, owner.UserId, SubmissionMode.Simulated, DateTime.UtcNow);
                    job.Location = "Kolkata";
                    pages.Applications.Add(new ApplicationRecord { UserId = owner.UserId, Job = job,
                        AnalysisKey = EmailJobRules.MatchKey(owner, settings), Status = ApplicationStatus.Submitted,
                        ReservedUtc = DateTime.UtcNow });
                }
                await pages.SaveChangesAsync();
                var one = await vacancies.ListAsync(owner.UserId, 1);
                var two = await vacancies.ListAsync(owner.UserId, 999);
                var firstHistory = await workspace.HistoryAsync(owner.UserId);
                var lastHistory = await workspace.HistoryAsync(owner.UserId, 999);
                Check(firstHistory.Items.Count == 10 && lastHistory.Number == 2 &&
                    lastHistory.Items.Count == firstHistory.Total - 10 &&
                    !lastHistory.Items.Select(a => a.Id).Intersect(firstHistory.Items.Select(a => a.Id)).Any(),
                    "History pages are distinct and clamp to the final page");
                Check(one.Items.Count == 10 && two.Number == 2 && two.Items.Count == 1 &&
                    one.Items.All(x => x.Job.Id != two.Items[0].Job.Id), "Stable SQL pagination and last-page clamping");
                settings.Locations = "Mumbai";
                await pages.SaveChangesAsync();
                Check((await vacancies.ListAsync(owner.UserId, 1)).Total == one.Total, "Changing location keeps verified matches");
                settings.UseLocation = true;
                await pages.SaveChangesAsync();
                Check((await vacancies.ListAsync(owner.UserId, 1)).Total <= 1, "Location filter removes other cities before pagination");
                settings.UseLocation = false;
                settings.Locations = "Kolkata";
                owner.Skills = "Python";
                await pages.SaveChangesAsync();
                Check((await vacancies.ListAsync(owner.UserId, 1)).Total == 0, "Changed skills hide outdated matches");
            }
        }
        finally
        {
            await using var db = factory.CreateDbContext(); await db.Database.EnsureDeletedAsync(); // Drop only randomly named test database.
            Directory.Delete(folder, true); // Delete only synthetic test storage.
        }
    }

    private sealed class TestFactory(DbContextOptions<JobDbContext> options) : IDbContextFactory<JobDbContext> { public JobDbContext CreateDbContext() => new(options); } // Short-lived real provider context.
    private sealed class FixtureResume : IResumeStorage
    {
        private readonly string path; // Synthetic file.
        public FixtureResume(string folder) { path = Path.Combine(folder, "fixture.pdf"); File.WriteAllText(path, "%PDF-1.4\nSYNTHETIC RESUME\n%%EOF"); }
        public string? Resolve(string? name) => name == "fixture.pdf" && File.Exists(path) ? path : null; // Only fixture storage.
        public Task<string> SaveAsync(Stream stream, string originalName, CancellationToken cancellationToken) => throw new NotSupportedException(); // Upload path not used in this test.
        public void Delete(string? generatedName) { } // Outer fixture cleans directory.
    }

    private sealed class GeminiFixture : HttpMessageHandler
    {
        public int Drafts { get; private set; } // Track second requests.
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.RequestUri?.Host == "generativelanguage.googleapis.com" && request.RequestUri.AbsolutePath.EndsWith(":generateContent") && request.Headers.Contains("x-goog-api-key"), "Official Gemini request shape and key header"); // Intercept only, no network.
            var raw = await request.Content!.ReadAsStringAsync(ct); // Inspect payload.
            Check(!raw.Contains("candidate@example.test") && !raw.Contains("0000000000") && !raw.Contains("hr@example.test") && !raw.Contains("hr@example.com") && !raw.Contains("synthetic-password"), "Gemini request omits candidate contact, recruiter mailbox and sender secret");
            using var parsed = JsonDocument.Parse(raw); // Read user data rather than matching prompt text.
            var dataText = parsed.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!; // Structured evidence.
            using var data = JsonDocument.Parse(dataText); // Actual JSON payload.
            object result;
            if (data.RootElement.TryGetProperty("post", out var post))
            {
                var preferences = data.RootElement.GetProperty("preferences");
                Check(!preferences.TryGetProperty("Locations", out _) && !preferences.TryGetProperty("RemoteCountry", out _), "Gemini receives no geographic preferences");
                var text = post.GetString()!; var company = text.Split(" is hiring")[0]; // Synthetic fixture pattern only.
                result = new GeminiAnalysis("match", "suitable", company, ".NET Developer", text.Contains("Mumbai") ? "Mumbai" : "Kolkata", "https://example.test/jobs/1", "OnSite", "FullTime", "Junior", 2, [], ["C#", "SQL"]); // Real-shaped fake response.
            }
            else
            {
                Drafts++; result = new GeneratedMail("Application for {{JobTitle}}", "I am applying for {{JobTitle}} at {{CompanyName}}.\n\nI have {{Experience}} of professional experience. My skills include {{Skills}}.");
            }
            var response = JsonSerializer.Serialize(new { candidates = new[] { new { finishReason = "STOP", content = new { parts = new[] { new { text = JsonSerializer.Serialize(result, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }) } } } } } }); // Actual Gemini envelope.
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") }; // Only fake response.
        }
    }
}
