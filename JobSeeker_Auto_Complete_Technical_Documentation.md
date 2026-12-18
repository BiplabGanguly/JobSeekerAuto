# JobSeeker Auto

**Technical handbook • Version 1.0 • 17 December 2026**

Developed and maintained by Biplab

Architecture / Development / Operations

Source baseline • JobSeekerAutoSource.slnx • .NET 10 • SQL Server • through migration 20261216184351_UseLocation

**First run** — Use a separate database and fictional profile. Keep real HR email off. The test button sends a real attachment. Preview can still call Gemini.

---

# Contents

- [1. Product and scope](#1-product-and-scope)
- [2. Technology and dependencies](#2-technology-and-dependencies)
- [3. Architecture and boundaries](#3-architecture-and-boundaries)
- [4. How to read and change the project](#4-how-to-read-and-change-the-project)
- [5. Source file reference](#5-source-file-reference)
- [6. Startup, routing and lifetimes](#6-startup-routing-and-lifetimes)
- [7. Database and relationships](#7-database-and-relationships)
- [8. Candidate onboarding](#8-candidate-onboarding)
- [9. From vacancy to application](#9-from-vacancy-to-application)
- [10. Gemini integration](#10-gemini-integration)
- [11. Sending and testing email](#11-sending-and-testing-email)
- [12. Workers, time and recovery](#12-workers-time-and-recovery)
- [13. Reading dashboard, matches and history](#13-reading-dashboard-matches-and-history)
- [14. Configuration reference](#14-configuration-reference)
- [15. Security and privacy review](#15-security-and-privacy-review)
- [16. Local installation and first preview](#16-local-installation-and-first-preview)
- [17. Windows Server deployment](#17-windows-server-deployment)
- [18. Verification and regression tests](#18-verification-and-regression-tests)
- [19. Troubleshooting and debugging](#19-troubleshooting-and-debugging)
- [20. Limitations and roadmap](#20-limitations-and-roadmap)
- [21. Glossary](#21-glossary)

For a first installation, start with chapter 16. For a missing email, read chapters 9, 13 and 19. For changes, use the file reference in chapter 5 and the SQL dictionary in chapter 7. All paths start at the solution directory unless a section says otherwise.

# 1. Product and scope

JobSeeker Auto helps a candidate turn a repeatable search into a set of traceable email applications. An operator supplies vacancies. The candidate supplies facts, a résumé and rules. A running server checks each vacancy and either records a reason to stop, prepares a preview or asks a mail server to accept an application.

On a traditional portal a person often browses listings and submits a form for each job. Here the shared input is a SQL table. The Matches page is a result of automated processing. Clicking an employer link opens it for the user. The worker never completes that website's forms.

**Example.** A junior developer lists C# and SQL, two years of experience and Kolkata. A Mumbai job can pass with the location box clear. With it selected, the advertised location must mention Kolkata. A qualifying preview lets the user inspect the prepared information without contacting HR. A later real run uses a separate submission mode and still needs capacity.

|Feature|Status|What that means|
|---|---|---|
|Private candidate account, profile and résumé|Implemented|One profile, preference row and sender per Identity user at most.|
|Catalog and matching|Implemented|Operator data, local screening, Gemini analysis and a local decision.|
|Location|Partially Implemented|Optional text filter. No radius, aliases or remote-country enforcement.|
|Automatic applications and tracking|Implemented|Preview or SMTP, daily reservations, history and outcome notices.|
|Screening answers|Partially Implemented|Validated and saved. No form-filling or automatic disclosure.|
|Delivery tracking|Partially Implemented|SMTP acceptance only. No inbox or reply confirmation.|
|Scraper, public search engine, admin editor, OAuth mailbox login, billing|Not Implemented|No corresponding active routes or providers.|
|Multiple independent worker hosts|Not Implemented|Recovery assumes a single active host.|
|Operational hardening|Recommended Improvement|See chapters 15 and 20.|

**Reading convention.** Descriptions of existing behavior and file entries are **Implemented** unless qualified. Gaps are **Not Implemented**, incomplete behavior is **Partially Implemented**, and proposed changes or deployment practices are **Recommended Improvement**. Examples illustrate behavior and are fictional.

**Evidence.** The solution, source, static resources, configuration structure, EF mappings, migrations, SQL and test fixtures were reviewed. The build and the verification entry point with a disposable SQL Server database passed in this workspace. No live Gemini request, SMTP delivery, production deployment, restore drill or fresh browser test was performed for this guide. Installed services, external quotas and production data cannot be inferred from source. The catalog below describes the fully migrated model. A local migration listing showed LimitDailyMailToTen pending even with UseLocation applied. Check each target independently.

# 2. Technology and dependencies

|Technology|Purpose|Project use|
|---|---|---|
|C# / .NET 10|Types, async I/O and runtime|One net10.0 Web SDK project. Nullable checks and implicit imports enabled.|
|ASP.NET Core|HTTP host and lifecycle|Middleware, routing, configuration, cookies, hosted services and dependency injection.|
|Razor Pages / Identity|Account HTTP requests|Register, sign in and sign out through normal posts that can change cookies.|
|Blazor Interactive Server|Interactive workspace|C# handlers run on the server through a browser circuit. Losing the circuit interrupts the UI.|
|HTML / CSS / JavaScript|Layout, responsive styling and events|Razor emits HTML. site.css styles it. Framework blazor.web.js starts interactivity. No separate custom JS build.|
|EF Core / SQL Server|Map objects and LINQ queries to relational data|Contexts from a factory, migrations, constraints and transactional claims.|
|Gemini / HttpClient / System.Text.Json|Interpret free text and draft|Two structured HTTP operations. No Gemini SDK dependency.|
|System.Net.Mail / SMTP|Send plain text and attachments|SmtpClient with TLS and the selected sender.|
|Data Protection|Protect saved mailbox secrets|File key ring and Windows DPAPI.|
|BackgroundService / PeriodicTimer|Run while the host lives|One automation loop and a separate outcome loop.|
|Python / Playwright / OpenSSL|Optional test tooling|External verification scripts only.|

The four direct NuGet references are pinned to **10.0.16**. Microsoft.AspNetCore.Identity.EntityFrameworkCore provides SQL-backed Identity stores. Microsoft.EntityFrameworkCore.SqlServer supplies SQL translation and the provider. Microsoft.EntityFrameworkCore.Design supplies design-time tooling and uses PrivateAssets=all. System.Security.Cryptography.Pkcs is an explicit cryptography package reference. No separate application-level PKCS signing workflow was found. The project also declares RequiresAspNetWebAssets. From the project directory use `dotnet list package --include-transitive` to audit the resolved dependency graph after restore. The separate local tool manifest pins dotnet-ef 10.0.16 with rollForward false.

# 3. Architecture and boundaries

```text
Browser -- HTTP --> Razor account pages --> Identity
   |                                          |
   +-- circuit --> Blazor pages               |
                       |                      |
                CandidateWorkspace            |
                EmailJobWorkspace             |
                       |                      v
Timer -> AutomationCycle -> store interfaces -> EF -> SQL
              |                 |                     ^
              |                 +-> private files     |
              v                                       |
     EmailApplicationProvider          ApplicationEmailWorker
         |              |                      |
     Gemini HTTPS   SMTP to HR         preview or SMTP to owner

Domain entities and Rules are shared by these paths.
```

This is a layered monolith. One executable hosts UI, integrations and both workers. Domain describes data and rules such as day boundaries. Application coordinates tasks and declares contracts. Infrastructure implements database, file, HTTP and mail access. Components and Pages handle interaction. SQL Server enforces relational rules even if two calls race. These are folders in one assembly, so dependency direction relies on code review. Some presentation code uses infrastructure types directly, including WorkerState.

A contract lets the same workflow use a fixture instead of a live sender. For example, the cycle requests IApplicationProvider. Program wires EmailApplicationProvider, which delegates network work to a planner and transport. TestEmailService requests ISmtpEmailTransport. EmailApplicationProvider and ApplicationEmailWorker request the concrete SmtpEmailTransport. Replacing only the interface registration would leave those two send paths unchanged. Scaling reads and splitting workers would require further work because scheduling, private files and recovery currently share a host.

# 4. How to read and change the project

## Directory tree



```text
.gitignore
JobSeekerAutoSource/
  App_Data/
    keys/
    resumes/
  Application/
    ApplicationEmail.cs
    ApplicationTracking.cs
    Automation.cs
    EmailJobs.cs
    Ports.cs
    TestEmail.cs
    Workspace.cs
  Components/
    App.razor
    Layout/
      MainLayout.razor
    OwnedPage.cs
    Pages/
      Dashboard.razor
      EmailSettings.razor
      Error.razor
      History.razor
      HistoryTable.razor
      Matches.razor
      Preferences.razor
      Profile.razor
    Routes.razor
    _Imports.razor
  Domain/
    Entities.cs
    Rules.cs
  Infrastructure/
    ApplicationEmailWorker.cs
    AutoApplyWorker.cs
    AutomationStore.cs
    EmailApplicationProvider.cs
    EmailJobStore.cs
    GeminiDraftPlanner.cs
    JobDbContext.cs
    Migrations/
      20261213072429_InitialSqlServer.Designer.cs
      20261213072429_InitialSqlServer.cs
      20261213085237_LimitDailyMailToTen.Designer.cs
      20261213085237_LimitDailyMailToTen.cs
      20261216184351_UseLocation.Designer.cs
      20261216184351_UseLocation.cs
      JobDbContextModelSnapshot.cs
    ResumeStorage.cs
    RevalidatingIdentityState.cs
    SenderAccounts.cs
    Verification/
      EmailAgentChecks.cs
    WorkspaceStore.cs
  JobSeekerAutoSource.csproj
  Pages/
    Account/
      Denied.cshtml
      Login.cshtml
      Login.cshtml.cs
      Logout.cshtml
      Logout.cshtml.cs
      Register.cshtml
      Register.cshtml.cs
    Shared/
      _AccountLayout.cshtml
    _ViewImports.cshtml
    _ViewStart.cshtml
  Program.cs
  Properties/
    launchSettings.json
  appsettings.Development.json
  appsettings.json
  dotnet-tools.json
  prompt.txt
  wwwroot/
    css/
      site.css
    favicon.ico
JobSeekerAutoSource.slnx
README.md
database/
  InitialSqlServer.sql
  JobsScrapData.sql
verification/
  RESULTS.md
  verify_browser.py
  verify_email_agent.py
```



The listing excludes .vs IDE caches, bin and obj build outputs, binary payloads and temporary files. App_Data is represented by directory names only. It contains sensitive runtime state and is excluded from publish. The favicon is listed as a reference only. EF designer files and the model snapshot are included because migrations depend on their metadata.

## A practical change trace

Follow **UseLocation** from Preferences.razor to PreferencesInput and CandidateWorkspace.SavePreferencesAsync. The service rejects an empty enabled list. WorkspaceStore copies the flag to JobPreference. The UseLocation migration adds a non-null bit defaulting to false. GeminiRules.Evaluate checks the extracted location. AutomationStore.ClaimAsync checks again. EmailJobStore.ListAsync filters existing results before counting them. Changing only the form would lose the choice after reload.

When adding another preference, decide whether old results can be filtered from saved facts. If they cannot, review MatchKey, LegacyMatchKey and the analysis version. Update both read and write paths, add a migration where needed, regenerate the DBA script, and test before and after a preference edit. Avoid editing already applied migrations.

## Read a rule in C#

This small example calls the actual domain and application helpers. It can be evaluated in a scratch test referencing the project. It performs no SQL or network operations.

```csharp
using JobSeekerAutoSource.Application;
using JobSeekerAutoSource.Domain;

var choice = new JobPreference {
    Locations = "Kolkata, Mumbai", UseLocation = true
};
bool allowed = EmailJobRules.MatchesLocation(choice, "Mumbai, India");
bool unknown = EmailJobRules.MatchesLocation(choice, "");
choice.UseLocation = false;
bool anywhere = EmailJobRules.MatchesLocation(choice, "Chennai");
var gap = Rules.MailInterval(10);
```

Expect allowed and anywhere to be true, unknown to be false and gap to equal 144 minutes. The disabled flag leaves the text intact. If this example passes but the UI still differs, inspect the saved preference and the literal location extracted from the post.

## Contracts to follow when debugging

|Returned value|Caller and interpretation|
|---|---|
|CandidateProfile? or JobPreference?|Workspace reads can return null during onboarding. ProcessUserAsync skips missing records.|
|SenderSummary? and SenderConnection?|GetAsync is for UI display. ConnectAsync can return null for a missing profile mapping or failed decryption. Keep the connection object server-side.|
|MatchResult|Metadata carries verified text. SkipReason stops the draft. MatchedSkills supplies the local substitutions.|
|PreparedApplication|Fields holds the letter. A skip can include metadata and a definitive flag. A definitive decision can be cached against the evidence version.|
|ClaimedApplication?|Null means no permission to proceed with this attempt. A successful result carries IDs, attempt key, file path and versions for the final check.|
|SubmissionResult|Status and reason drive completion. ConfirmationId is optional. Real SMTP need not provide an employer reference.|
|VacancyPage and HistoryPage|Items is one page. Number is clamped to the valid range. Total counts the filtered query before paging.|

# 5. Source file reference

Paths here are relative to JobSeekerAutoSource/. The prefix ../ goes up to the solution folder. In signatures, Task means completion, Task<T> yields T, a question mark permits null, and ct is a cancellation signal. An interface describes a contract. Matching implementations appear under Infrastructure. UI handlers usually update component state and return completion. Line numbers refer to this snapshot.

## Solution root

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|.gitignore|..|Exclude generated and private state|Git|
|JobSeekerAutoSource.slnx|..|Open the single project|.NET SDK|
|README.md|..|Operator quick start|Solution and SQL|

## JobSeekerAutoSource

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|JobSeekerAutoSource.csproj|.|Configure build and publish|Web SDK, NuGet|
|Program.cs|.|Assemble and run the host|Identity, EF, all service layers|
|appsettings.Development.json|.|Override development logging|ASP.NET Core configuration|
|appsettings.json|.|Supply base host options|Configuration providers|
|dotnet-tools.json|.|Pin the EF command|dotnet tool restore|
|prompt.txt|.|Define two model tasks|GeminiPrompt and JSON schemas|

## JobSeekerAutoSource/Application

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|ApplicationEmail.cs|Application|Snapshot and compose owner notices|PreparedApplication and ApplicationRecord|
|ApplicationTracking.cs|Application|Classify attempts and aggregate days|ApplicationRecord|
|Automation.cs|Application|Orchestrate a cycle|IAutomationStore, workspace, provider and files|
|EmailJobs.cs|Application|Screen vacancies and validate model output|Domain rules, regex and mail parser|
|Ports.cs|Application|Define integration contracts|Domain entities|
|TestEmail.cs|Application|Validate and throttle explicit test sends|Sender accounts, storage and transport|
|Workspace.cs|Application|Validate editor input and expose dashboard data|IWorkspaceStore, IResumeStorage and Rules|

## JobSeekerAutoSource/Components

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|App.razor|Components|Host the interactive document|Routes, site.css and Blazor script|
|OwnedPage.cs|Components|Resolve the current user|AuthenticationStateProvider and CandidateWorkspace|
|Routes.razor|Components|Choose authorized components|Router, MainLayout and auth state|
|_Imports.razor|Components|Share component namespaces|Blazor and application namespaces|

## JobSeekerAutoSource/Components/Layout

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|MainLayout.razor|Components/Layout|Wrap workspace navigation|Routes and account links|

## JobSeekerAutoSource/Components/Pages

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|Dashboard.razor|Components/Pages|Show onboarding and cycle counters|OwnedPage, WorkerState, sender and planner|
|EmailSettings.razor|Components/Pages|Connect a sender and test it|ISenderAccounts, planner and TestEmailService|
|Error.razor|Components/Pages|Display a failure page|Production exception middleware|
|History.razor|Components/Pages|Search and page activity|OwnedPage and HistoryTable|
|HistoryTable.razor|Components/Pages|Render reusable activity rows|ApplicationTracking and Rules|
|Matches.razor|Components/Pages|List reserved verified jobs|EmailJobWorkspace|
|Preferences.razor|Components/Pages|Edit rules and consents|OwnedPage, PreferencesInput|
|Profile.razor|Components/Pages|Edit profile and select upload|OwnedPage, ProfileInput and InputFile|

## JobSeekerAutoSource/Domain

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|Entities.cs|Domain|Describe persisted state and enums|JobDbContext|
|Rules.cs|Domain|Centralize deterministic rules|TimeZoneInfo and URI parsing|

## JobSeekerAutoSource/Infrastructure

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|ApplicationEmailWorker.cs|Infrastructure|Dispatch outcome notifications|Context factory, sender and SMTP|
|AutoApplyWorker.cs|Infrastructure|Schedule automation and expose timing|Scope factory, AutomationCycle and configuration|
|AutomationStore.cs|Infrastructure|Synchronize jobs and reserve slots|JobDbContext, storage and date window|
|EmailApplicationProvider.cs|Infrastructure|Prepare and submit recruiter mail|Planner, workspace, sender and SMTP|
|EmailJobStore.cs|Infrastructure|Query verified vacancy pages|Context factory and date window|
|GeminiDraftPlanner.cs|Infrastructure|Read prompt and call Gemini|HttpClient, GeminiRules and JSON|
|JobDbContext.cs|Infrastructure|Map Identity and app tables|EF Core SQL Server|
|ResumeStorage.cs|Infrastructure|Write and resolve private files|Host content root, ZIP and file APIs|
|RevalidatingIdentityState.cs|Infrastructure|Recheck signed-in circuits|Identity manager and service scope|
|SenderAccounts.cs|Infrastructure|Protect and retrieve mailbox settings|Context factory, Data Protection and SMTP profiles|
|WorkspaceStore.cs|Infrastructure|Persist profiles and calculate activity|Context factory, Rules and ResumeStorage|

## JobSeekerAutoSource/Infrastructure/Migrations

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|20261213072429_InitialSqlServer.Designer.cs|Infrastructure/Migrations|Model after InitialSqlServer|EF migration tooling|
|20261213072429_InitialSqlServer.cs|Infrastructure/Migrations|Apply or reverse InitialSqlServer|MigrationBuilder|
|20261213085237_LimitDailyMailToTen.Designer.cs|Infrastructure/Migrations|Model after LimitDailyMailToTen|EF migration tooling|
|20261213085237_LimitDailyMailToTen.cs|Infrastructure/Migrations|Apply or reverse LimitDailyMailToTen|MigrationBuilder|
|20261216184351_UseLocation.Designer.cs|Infrastructure/Migrations|Model after UseLocation|EF migration tooling|
|20261216184351_UseLocation.cs|Infrastructure/Migrations|Apply or reverse UseLocation|MigrationBuilder|
|JobDbContextModelSnapshot.cs|Infrastructure/Migrations|Represent latest EF design state|EF migration tooling|

## JobSeekerAutoSource/Infrastructure/Verification

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|EmailAgentChecks.cs|Infrastructure/Verification|Verify contracts and integrations|Fake HttpMessageHandler, optional SQL and local SMTP|

## JobSeekerAutoSource/Pages

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|_ViewImports.cshtml|Pages|Import Razor Page helpers|MVC Tag Helpers|
|_ViewStart.cshtml|Pages|Choose account layout|Shared account layout|

## JobSeekerAutoSource/Pages/Account

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|Denied.cshtml|Pages/Account|Show access denial|Identity cookie options|
|Login.cshtml|Pages/Account|Collect sign-in credentials|LoginModel|
|Login.cshtml.cs|Pages/Account|Authenticate a password|SignInManager|
|Logout.cshtml|Pages/Account|Confirm sign-out|LogoutModel|
|Logout.cshtml.cs|Pages/Account|Clear the login session|SignInManager|
|Register.cshtml|Pages/Account|Collect registration fields|RegisterModel|
|Register.cshtml.cs|Pages/Account|Create and sign in a local user|UserManager and SignInManager|

## JobSeekerAutoSource/Pages/Shared

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|_AccountLayout.cshtml|Pages/Shared|Render account page shell|Razor Pages and CSS|

## JobSeekerAutoSource/Properties

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|launchSettings.json|Properties|Launch local HTTP profile|dotnet run and IDE|

## JobSeekerAutoSource/wwwroot

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|favicon.ico|wwwroot|Identify browser tab|App.razor|

## JobSeekerAutoSource/wwwroot/css

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|site.css|wwwroot/css|Style forms, lists and responsive layout|App and account markup|

## database

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|InitialSqlServer.sql|../database|Provision migrated SQL schema|SQL Server and EF history|
|JobsScrapData.sql|../database|Inspect and seed vacancies|JobsScrapData|

## verification

|File Name|Location|Purpose|Dependencies|
|---|---|---|---|
|RESULTS.md|../verification|Historical verification record|Python and C# fixtures|
|verify_browser.py|../verification|Exercise published UI|Playwright, pymssql, local SMTP|
|verify_email_agent.py|../verification|Inspect SMTP messages locally|Python, OpenSSL, dotnet|

## File notes and callable signatures

### ../.gitignore

Exclude generated and private state. At staging, protects local keys, databases and resumes from ordinary adds. Removing patterns can expose future files. Already tracked secrets require separate remediation.

### ../JobSeekerAutoSource.slnx

Open the single project. Read by the IDE and solution build. A stale relative path breaks solution discovery even if project builds work.

### ../README.md

Operator quick start. Read before setup. Recheck old assumptions against Program, migrations and tests when changing defaults.

### JobSeekerAutoSource.csproj

Configure build and publish. Read during restore, build and publish. Changing content items can omit the prompt or accidentally publish sensitive files.

### Program.cs

Assemble and run the host. Process entry receives args. Registers services, maps routes and runs until stopped. Missing registrations fail when dependent services resolve. See chapter 6.

### appsettings.Development.json

Override development logging. Loaded under Development. Its absence leaves base settings in effect unless other overrides apply.

### appsettings.json

Supply base host options. Read by Program and workers. Bad profiles can abort startup. Changing catalog time zone changes which rows qualify.

### dotnet-tools.json

Pin the EF command. Used by developers and release scripts. Removing it makes tooling depend on the machine configuration.

### prompt.txt

Define two model tasks. Read by Program at startup. Missing or malformed sections can prevent startup. Changing instructions alters the analysis version.

### Application/ApplicationEmail.cs

Snapshot and compose owner notices. ClaimAsync captures ordered fields and attachment description. Dispatch and the owner endpoint compose from stored values. Changing Compose can change the display of past records.

**Types** — ApplicationEmail.



```text
10  public static string FormatInformation(PreparedApplication prepared,
      string resumePath)
23  public static (string Subject, string Body) Compose(ApplicationRecord
      record)
```

### Application/ApplicationTracking.cs

Classify attempts and aggregate days. WorkspaceStore and HistoryTable use these helpers. Incorrect Sent logic would count previews or ambiguous outcomes as real.

**Types** — DailyMailCount, HistoryPage, ApplicationTracking.



```text
10  public static int PageCount(int count)
15  public static string MailStatus(ApplicationRecord a)
26  public static string Company(ApplicationRecord a)
27  public static string Role(ApplicationRecord a)
28  public static string Recipient(ApplicationRecord a)
29  public static bool Sent(ApplicationRecord a)
31  public static IReadOnlyList<DailyMailCount>
      DailyTotals(IEnumerable<DateTime> accepted, string zoneId, DateTime
      now)
```

### Application/Automation.cs

Orchestrate a cycle. AutoApplyWorker resolves the cycle. ProcessJobAsync returns whether to stop this user's loop. Moving external calls before the claim risks duplicates.

**Types** — IAutomationStore, ClaimedApplication, AutomationCycle.



```text
8  Task RecoverInterruptedAsync(CancellationToken ct)
9  Task<IReadOnlyList<string>> EnabledUsersAsync(CancellationToken ct)
10  Task<IReadOnlyList<JobPosting>> JobsAsync(string userId,
      JobPreference preference, CancellationToken ct)
11  Task<bool> IsRetryableAsync(string userId, int jobId, string
      analysisKey, CancellationToken ct)
12  Task<bool> HasRoomAsync(string userId, JobPreference preference,
      CancellationToken ct)
13  Task NoteAsync(string userId, JobPosting job, ApplicationStatus
      status, string reason, CancellationToken ct, string analysisKey =
      "", JobMetadata? metadata = null)
14  Task<ClaimedApplication?> ClaimAsync(CandidateProfile profile,
      JobPreference preference, JobPosting job, PreparedApplication
      prepared, bool supported, CancellationToken ct)
15  Task<bool> StillEnabledAsync(ClaimedApplication claim,
      CancellationToken ct)
16  Task CompleteAsync(int id, SubmissionResult result, bool releaseSlot,
      CancellationToken ct)
22  public sealed class AutomationCycle(IAutomationStore store,
      IWorkspaceStore workspace, IApplicationProvider provider,
      IResumeStorage resumes, ILogger<AutomationCycle> logger)
24  public Task RecoverInterruptedAsync(CancellationToken ct)
25  public async Task RunAsync(CancellationToken ct)
36  private async Task ProcessUserAsync(string userId, CancellationToken
      ct)
52  private async Task<bool> ProcessJobAsync(CandidateProfile profile,
      JobPreference preference, JobPosting job, CancellationToken ct)
```

### Application/EmailJobs.cs

Screen vacancies and validate model output. Used by planner, provider, stores and test mail. A null rejection means eligible for the next stage. Changes affect matching, recipient handling and rendered letters.

**Types** — SenderSummary, TransportChoice, SenderInput, SenderConnection, JobQueueItem, VacancyPage, IEmailJobStore, ISenderAccounts, EmailJobWorkspace, ScrapedPostWindow, EmailJobRules, JobMetadata, GeminiAnalysis, MatchResult, GeneratedMail, EmailDraft, IEmailDraftPlanner, ApplicationLetter, GeminiRules.



```text
28  public static int PageCount(int total)
33  Task<VacancyPage> ListAsync(string userId, int page,
      CancellationToken ct = default)
39  Task<SenderSummary?> GetAsync(string userId, CancellationToken ct =
      default)
40  Task SaveAsync(string userId, SenderInput input, CancellationToken ct
      = default)
41  Task DisconnectAsync(string userId, CancellationToken ct = default)
42  Task<SenderConnection?> ConnectAsync(string userId, CancellationToken
      ct)
46  public sealed class EmailJobWorkspace(IEmailJobStore store)
48  public Task<VacancyPage> ListAsync(string owner, int page,
      CancellationToken ct = default)
52  public sealed class ScrapedPostWindow(string timeZoneId)
54  public DateOnly Today(DateTime utc)
55  public bool Includes(DateOnly posted, DateTime utc)
65  public static bool SafeHeader(string value)
66  public static string SingleAddress(string value)
73  private static string Hash(string value)
75  public static string MatchKey(CandidateProfile profile, JobPreference
      pref)
82  public static string LegacyMatchKey(CandidateProfile profile,
      JobPreference pref)
88  public static string DuplicateKey(string owner, JobsScrapData row,
      SubmissionMode mode)
89  public static string RecipientRoleKey(string mail, string company,
      string role)
90  public static bool Valid(JobsScrapData row, ScrapedPostWindow window,
      DateTime now)
96  public static JobPosting Snapshot(JobsScrapData row, string owner,
      SubmissionMode mode, DateTime now)
103  public static bool MatchesCatalog(JobPosting job, JobsScrapData?
      row, ScrapedPostWindow window, DateTime now)
105  public static bool MatchesLocation(JobPreference pref, string
      location)
108  public static bool Mentions(string text, string term)
116  public static IEnumerable<string> MatchingSkills(string
      redactedPost, CandidateProfile profile)
119  public static string? Reject(JobPosting job, CandidateProfile
      profile, JobPreference preference)
130  public static string RedactMail(string text)
144  Task<MatchResult> AnalyzeAsync(JobPosting job, CandidateProfile
      profile, JobPreference preference, CancellationToken ct)
145  Task<EmailDraft> DraftAsync(JobPosting job, CandidateProfile
      profile, MatchResult match, CancellationToken ct)
150  public static string Experience(decimal years)
157  public static (string Subject, string Body) Format(CandidateProfile
      profile, string subject, string paragraphs)
185  private static string Literal(string? value, string source, int max)
190  public static MatchResult Evaluate(JobPosting job, CandidateProfile
      profile, JobPreference pref, GeminiAnalysis plan)
212  public static EmailDraft Render(GeneratedMail generated,
      CandidateProfile profile, MatchResult match)
```

### Application/Ports.cs

Define integration contracts. AutomationCycle passes PreparedApplication and receives SubmissionResult through these contracts. Contract changes require both adapters and fixtures to agree.

**Types** — IApplicationProvider, PreparedApplication, SubmissionResult, IResumeStorage.



```text
11  Task<PreparedApplication> PrepareAsync(JobPosting job,
      CandidateProfile profile, CancellationToken cancellationToken)
12  Task<SubmissionResult> SubmitAsync(JobPosting job,
      PreparedApplication prepared, string resumePath, string attemptKey,
      CancellationToken cancellationToken)
18  public static PreparedApplication Skip(string reason, bool definitive
      = false, JobMetadata? metadata = null)
27  Task<string> SaveAsync(Stream stream, string originalName,
      CancellationToken cancellationToken)
28  string? Resolve(string? generatedName)
29  void Delete(string? generatedName)
```

### Application/TestEmail.cs

Validate and throttle explicit test sends. EmailSettings calls SendAsync with owner and recipient. Returns a user-facing result. Changing the throttle can allow excess real test mail.

**Types** — ISmtpEmailTransport, TestEmailInput, TestEmailResult, TestEmailThrottle, TestEmailService.



```text
11  Task SendAsync(SenderConnection connection, string to, string
      subject, string body, string? resumePath, CancellationToken ct)
27  public bool TryReserve(string owner, DateTime now)
44  public sealed class TestEmailService(IWorkspaceStore workspace,
      IResumeStorage resumes, ISenderAccounts senders,
      ISmtpEmailTransport smtp, TestEmailThrottle throttle)
46  public static (string Subject, string Body) Compose(CandidateProfile
      profile, JobPreference? preferences)
59  public async Task<TestEmailResult> SendAsync(string owner,
      TestEmailInput input, CancellationToken ct = default)
```

### Application/Workspace.cs

Validate editor input and expose dashboard data. Owned pages call CandidateWorkspace. It coordinates file and SQL writes. Bypassing this service loses validation or cleanup.

**Types** — ProfileInput, PreferencesInput, DashboardData, IWorkspaceStore, CandidateWorkspace.



```text
39  Task<CandidateProfile?> GetProfileAsync(string userId,
      CancellationToken ct = default)
40  Task<JobPreference?> GetPreferencesAsync(string userId,
      CancellationToken ct = default)
41  Task SaveProfileAsync(string userId, ProfileInput input, string?
      newResume, CancellationToken ct = default)
42  Task SavePreferencesAsync(string userId, PreferencesInput input,
      CancellationToken ct = default)
43  Task SetEnabledAsync(string userId, bool enabled, CancellationToken
      ct = default)
44  Task<HistoryPage> HistoryAsync(string userId, int page, string
      search, string status, CancellationToken ct = default)
45  Task<DashboardData> DashboardAsync(string userId, CancellationToken
      ct = default)
49  public sealed class CandidateWorkspace(IWorkspaceStore store,
      IResumeStorage resumes)
51  public Task<CandidateProfile?> ProfileAsync(string id,
      CancellationToken ct = default)
52  public Task<JobPreference?> PreferencesAsync(string id,
      CancellationToken ct = default)
53  public Task<HistoryPage> HistoryAsync(string id, int page, string
      search, string status, CancellationToken ct = default)
55  public Task<DashboardData> DashboardAsync(string id,
      CancellationToken ct = default)
57  public async Task SaveProfileAsync(string id, ProfileInput input,
      Stream? resume, string? fileName, CancellationToken ct = default)
69  public async Task SavePreferencesAsync(string id, PreferencesInput
      input, CancellationToken ct = default)
83  public async Task SetEnabledAsync(string id, bool enabled,
      CancellationToken ct = default)
89  private async Task RequireReadyAsync(string id, CancellationToken ct)
```

### Components/App.razor

Host the interactive document. Mapped by Program. Its HTML shell loads assets before circuit startup. Removing the script disables interactive handlers.

### Components/OwnedPage.cs

Resolve the current user. Inherited by private pages. Returns a trusted ID or throws. Accepting a form ID here would break owner isolation.

**Types** — OwnedPage.



```text
13  protected async Task<string> OwnerAsync()
```

### Components/Routes.razor

Choose authorized components. App renders it after the circuit connects. Broken route discovery affects all workspace navigation.

### Components/_Imports.razor

Share component namespaces. Applied at Razor compilation throughout Components. Missing imports can break many components simultaneously.

### Components/Layout/MainLayout.razor

Wrap workspace navigation. Receives the page body on navigation. Check mobile navigation and sign-out when editing links.

### Components/Pages/Dashboard.razor

Show onboarding and cycle counters. The root page polls data, toggles automation and renders HistoryTable. A missing cancellation path can leave polling active.



```text
97  protected override async Task OnInitializedAsync()
102  private async Task RefreshLoopAsync(CancellationToken ct)
112  public async ValueTask DisposeAsync()
118  private string FormatUtc(DateTime? utc)
125  private async Task LoadAsync()
133  private async Task ToggleAsync()
```

### Components/Pages/EmailSettings.razor

Connect a sender and test it. Loads a non-secret summary and submits edits. Check disconnect and repeated-click handling after form changes.



```text
82  protected override async Task OnInitializedAsync()
93  private async Task SaveAsync()
109  private async Task SendTestAsync()
120  private async Task DisconnectAsync()
```

### Components/Pages/Error.razor

Display a failure page. Reached through /error. Keep diagnostics safe for public display. Removing the route breaks the configured exception destination.

### Components/Pages/History.razor

Search and page activity. LoadAsync fetches filtered owner records. Test rapid searches, page reset and stale results when editing debounce behavior.



```text
66  protected override Task OnInitializedAsync()
67  private Task ResetAsync()
69  private async Task LoadAsync(int page, bool debounce = false)
```

### Components/Pages/HistoryTable.razor

Render reusable activity rows. Dashboard and History pass Records. Shows timestamps and private outcome links. Changing labels can misrepresent delivery.

### Components/Pages/Matches.razor

List reserved verified jobs. Handles both /jobs and /matches. It reads paged results. Removing an alias breaks bookmarks.



```text
53  protected override Task OnInitializedAsync()
54  private async Task LoadAsync(int page = 1)
```

### Components/Pages/Preferences.razor

Edit rules and consents. Loads saved settings and saves through CandidateWorkspace. Missing load bindings can reset stored flags. Test a round trip.



```text
72  protected override async Task OnInitializedAsync()
84  private async Task SaveAsync()
```

### Components/Pages/Profile.razor

Edit profile and select upload. Loads saved fields and supplies a stream to the workspace. Test retaining a file during text-only edits.



```text
64  protected override async Task OnInitializedAsync()
78  private void SelectFile(InputFileChangeEventArgs args)
84  private async Task SaveAsync()
```

### Domain/Entities.cs

Describe persisted state and enums. Stores, rules, pages and workers share these types. Changing persisted properties may need a migration. Reordering numeric enums can reinterpret history.

**Types** — WorkArrangement, EmploymentType, ExperienceLevel, ApplicationStatus, SubmissionMode, ApplicationEmailStatus, CandidateProfile, JobPreference, JobPosting, ApplicationRecord, SenderAccount, JobsScrapData.

### Domain/Rules.cs

Centralize deterministic rules. Called by workspaces, stores and pages. DayBounds errors change quota dates and MailInterval errors change spacing. Keep daylight-saving tests.

**Types** — Rules.



```text
6  public static TimeSpan MailInterval(int limit)
11  public static string PublicApplyUrl(string? value)
14  public static string[] List(string value)
17  public static bool Contains(string csv, string value)
20  public static Dictionary<string, string> Answers(string text)
33  public static (DateTime Start, DateTime End) DayBounds(DateTime utc,
      string zoneId)
```

### Infrastructure/ApplicationEmailWorker.cs

Dispatch outcome notifications. Hosted loop claims Pending notices and tracks their independent results. Removing it leaves notifications pending after applications.

**Types** — ApplicationMailOptions, ApplicationEmailWorker.



```text
21  public sealed class
      ApplicationEmailWorker(IDbContextFactory<JobDbContext> factory,
      ApplicationMailOptions options, ISenderAccounts senders,
      SmtpEmailTransport smtp, ILogger<ApplicationEmailWorker> logger) :
      BackgroundService
23  protected override async Task ExecuteAsync(CancellationToken
      stoppingToken)
47  private async Task DispatchAsync(CancellationToken ct)
114  private static bool IsConfigured(ApplicationMailOptions settings)
```

### Infrastructure/AutoApplyWorker.cs

Schedule automation and expose timing. Hosted loop recovers interrupted rows and runs cycles. Dashboard reads WorkerState. Without it there is no automatic discovery.

**Types** — WorkerState, AutoApplyWorker.



```text
18  private static DateTime? ReadUtc(ref long ticks)
19  public void Configure(int seconds)
20  public void MarkStarted()
21  public void MarkWaiting(DateTime nextUtc)
24  public void MarkCompleted()
28  public sealed class AutoApplyWorker(IServiceScopeFactory scopes,
      IConfiguration configuration, WorkerState state,
      ILogger<AutoApplyWorker> logger) : BackgroundService
30  protected override async Task ExecuteAsync(CancellationToken
      stoppingToken)
```

### Infrastructure/AutomationStore.cs

Synchronize jobs and reserve slots. Called by AutomationCycle. Owns transactions, deduplication and completion. Test crashes and parallel claims before changing query order.

**Types** — AutomationStore.



```text
8  public sealed class AutomationStore(IDbContextFactory<JobDbContext>
      factory, IResumeStorage resumes, ScrapedPostWindow window) :
      IAutomationStore
10  public async Task RecoverInterruptedAsync(CancellationToken ct)
20  public async Task<IReadOnlyList<string>>
      EnabledUsersAsync(CancellationToken ct)
26  public async Task<IReadOnlyList<JobPosting>> JobsAsync(string userId,
      JobPreference preference, CancellationToken ct)
70  public async Task<bool> IsRetryableAsync(string userId, int jobId,
      string analysisKey, CancellationToken ct)
79  public async Task<bool> HasRoomAsync(string userId, JobPreference
      preference, CancellationToken ct)
85  internal static async Task<DateTime?> NextMailAsync(JobDbContext db,
      string userId, int limit, CancellationToken ct)
92  private static async Task<bool> SlotAvailableAsync(JobDbContext db,
      string userId, JobPreference preference, DateTime now,
      CancellationToken ct)
103  private static void ApplyMetadata(JobPosting job, JobMetadata
      metadata)
110  private static bool CanReconsider(ApplicationRecord? record)
112  public async Task NoteAsync(string userId, JobPosting job,
      ApplicationStatus status, string reason, CancellationToken ct,
      string analysisKey = "", JobMetadata? metadata = null)
134  public async Task<ClaimedApplication?> ClaimAsync(CandidateProfile
      profile, JobPreference preference, JobPosting job,
      PreparedApplication prepared, bool supported, CancellationToken ct)
188  public async Task<bool> StillEnabledAsync(ClaimedApplication claim,
      CancellationToken ct)
200  public async Task CompleteAsync(int id, SubmissionResult result,
      bool releaseSlot, CancellationToken ct)
```

### Infrastructure/EmailApplicationProvider.cs

Prepare and submit recruiter mail. AutomationCycle calls the provider. The shared transport also serves tests and outcomes. A mode check regression can cause accidental delivery.

**Types** — SmtpEmailTransport, EmailApplicationProvider.



```text
12  public async Task SendAsync(SenderConnection connection, string to,
      string subject, string body, string? resumePath, CancellationToken
      ct)
31  public sealed class EmailApplicationProvider(IEmailDraftPlanner
      planner, ISenderAccounts senders, IWorkspaceStore workspace,
      SmtpEmailTransport smtp) : IApplicationProvider
37  public async Task<PreparedApplication> PrepareAsync(JobPosting job,
      CandidateProfile profile, CancellationToken ct)
67  public async Task<SubmissionResult> SubmitAsync(JobPosting job,
      PreparedApplication prepared, string resumePath, string attemptKey,
      CancellationToken ct)
```

### Infrastructure/EmailJobStore.cs

Query verified vacancy pages. EmailJobWorkspace calls ListAsync. Keep eligibility filtering before Count and paging to avoid empty or misleading pages.

**Types** — EmailJobStore.



```text
7  public sealed class EmailJobStore(IDbContextFactory<JobDbContext>
      factory, ScrapedPostWindow window) : IEmailJobStore
9  public async Task<VacancyPage> ListAsync(string userId, int page,
      CancellationToken ct = default)
```

### Infrastructure/GeminiDraftPlanner.cs

Read prompt and call Gemini. The provider requests analysis before a draft. Changing output names requires synchronized schemas, records, prompt and fake responses.

**Types** — GeminiOptions, GeminiPrompt, GeminiDraftPlanner.



```text
32  public sealed class GeminiDraftPlanner(HttpClient http, GeminiOptions
      options, GeminiPrompt prompt) : IEmailDraftPlanner
38  public async Task<MatchResult> AnalyzeAsync(JobPosting job,
      CandidateProfile profile, JobPreference preference,
      CancellationToken ct)
48  public async Task<EmailDraft> DraftAsync(JobPosting job,
      CandidateProfile profile, MatchResult match, CancellationToken ct)
57  private async Task<T> GenerateAsync<T>(string instruction, object
      evidence, string schema, CancellationToken ct)
```

### Infrastructure/JobDbContext.cs

Map Identity and app tables. Factory creates contexts for stores and endpoints. Mapping changes affect generated SQL. Review the next migration for unintended data loss.

**Types** — JobDbContext.



```text
9  public sealed class JobDbContext(DbContextOptions<JobDbContext>
      options) : IdentityDbContext<IdentityUser>(options)
18  protected override void OnModelCreating(ModelBuilder model)
```

### Infrastructure/ResumeStorage.cs

Write and resolve private files. Workspace saves a stream and stores the returned name. Download, tests and claims use Resolve. Changes to naming can make existing files inaccessible.

**Types** — ResumeStorage.



```text
8  public sealed class ResumeStorage(IWebHostEnvironment environment) :
      IResumeStorage
13  public async Task<string> SaveAsync(Stream stream, string
      originalName, CancellationToken cancellationToken)
45  public string? Resolve(string? generatedName)
52  public void Delete(string? generatedName)
```

### Infrastructure/RevalidatingIdentityState.cs

Recheck signed-in circuits. Registered by Program. Periodic validation compares the security stamp. Removing the check can prolong stale sessions.

**Types** — RevalidatingIdentityState.



```text
9  public sealed class RevalidatingIdentityState(ILoggerFactory logger,
      IServiceScopeFactory scopes) :
      RevalidatingServerAuthenticationStateProvider(logger)
13  protected override async Task<bool>
      ValidateAuthenticationStateAsync(AuthenticationState state,
      CancellationToken cancellationToken)
```

### Infrastructure/SenderAccounts.cs

Protect and retrieve mailbox settings. Settings saves a protected secret. Provider and notice worker request transient connections. Changing protection purpose can invalidate existing ciphertext.

**Types** — SmtpProfile, SenderAccounts.



```text
19  public sealed class SenderAccounts(IDbContextFactory<JobDbContext>
      factory, IDataProtectionProvider protection,
      IReadOnlyList<SmtpProfile> profiles) : ISenderAccounts
22  private IDataProtector Protector(string owner)
24  public async Task<SenderSummary?> GetAsync(string userId,
      CancellationToken ct = default)
30  public async Task SaveAsync(string userId, SenderInput input,
      CancellationToken ct = default)
46  public async Task DisconnectAsync(string userId, CancellationToken ct
      = default)
52  public async Task<SenderConnection?> ConnectAsync(string userId,
      CancellationToken ct)
```

### Infrastructure/WorkspaceStore.cs

Persist profiles and calculate activity. Workspace and provider read owner data here. Saving preferences updates version timestamps. Changing query filters alters dashboard and history counts.

**Types** — WorkspaceStore.



```text
8  public sealed class WorkspaceStore(IDbContextFactory<JobDbContext>
      factory, IResumeStorage resumes) : IWorkspaceStore
10  public async Task<CandidateProfile?> GetProfileAsync(string userId,
      CancellationToken ct = default)
16  public async Task<JobPreference?> GetPreferencesAsync(string userId,
      CancellationToken ct = default)
22  public async Task SaveProfileAsync(string userId, ProfileInput input,
      string? newResume, CancellationToken ct = default)
38  public async Task SavePreferencesAsync(string userId,
      PreferencesInput input, CancellationToken ct = default)
55  public async Task SetEnabledAsync(string userId, bool enabled,
      CancellationToken ct = default)
75  public async Task<HistoryPage> HistoryAsync(string userId, int page =
      1, string search = "", string status = "", CancellationToken ct =
      default)
108  public async Task<DashboardData> DashboardAsync(string userId,
      CancellationToken ct = default)
```

### Infrastructure/Migrations/20261213072429_InitialSqlServer.Designer.cs

Model after InitialSqlServer. Generated BuildTargetModel metadata for this migration. Keep paired with its migration. Removing it can affect discovery and scripting.

**Types** — InitialSqlServer.



```text
19  protected override void BuildTargetModel(ModelBuilder modelBuilder)
```

### Infrastructure/Migrations/20261213072429_InitialSqlServer.cs

Apply or reverse InitialSqlServer. EF invokes Up on upgrade and Down on rollback. Creates the base schema. Downgrade can remove all application data.

**Types** — InitialSqlServer.



```text
12  protected override void Up(MigrationBuilder migrationBuilder)
455  protected override void Down(MigrationBuilder migrationBuilder)
```

### Infrastructure/Migrations/20261213085237_LimitDailyMailToTen.Designer.cs

Model after LimitDailyMailToTen. Generated BuildTargetModel metadata for this migration. Keep paired with its migration. Removing it can affect discovery and scripting.

**Types** — LimitDailyMailToTen.



```text
19  protected override void BuildTargetModel(ModelBuilder modelBuilder)
```

### Infrastructure/Migrations/20261213085237_LimitDailyMailToTen.cs

Apply or reverse LimitDailyMailToTen. EF invokes Up on upgrade and Down on rollback. Clamps high limits before narrowing the SQL check. Old limits cannot be inferred after downgrade.

**Types** — LimitDailyMailToTen.



```text
11  protected override void Up(MigrationBuilder migrationBuilder)
26  protected override void Down(MigrationBuilder migrationBuilder)
```

### Infrastructure/Migrations/20261216184351_UseLocation.Designer.cs

Model after UseLocation. Generated BuildTargetModel metadata for this migration. Keep paired with its migration. Removing it can affect discovery and scripting.

**Types** — UseLocation.



```text
19  protected override void BuildTargetModel(ModelBuilder modelBuilder)
```

### Infrastructure/Migrations/20261216184351_UseLocation.cs

Apply or reverse UseLocation. EF invokes Up on upgrade and Down on rollback. Adds the optional filter flag. Reversal loses location choices for the flag.

**Types** — UseLocation.



```text
11  protected override void Up(MigrationBuilder migrationBuilder)
22  protected override void Down(MigrationBuilder migrationBuilder)
```

### Infrastructure/Migrations/JobDbContextModelSnapshot.cs

Represent latest EF design state. Used for model diffs when adding a migration. A stale snapshot can generate duplicate or missing operations.

**Types** — JobDbContextModelSnapshot.



```text
16  protected override void BuildModel(ModelBuilder modelBuilder)
```

### Infrastructure/Verification/EmailAgentChecks.cs

Verify contracts and integrations. Program calls RunAsync in verification mode. Failure throws. Keep simulated inputs isolated and update fixtures with contract changes.

**Types** — EmailAgentChecks, TestFactory, FixtureResume, GeminiFixture.



```text
17  private static void Check(bool value, string message)
23  private static CandidateProfile Profile()
24  private static JobPreference Pref(bool real = false)
25  private static JobsScrapData Post(DateOnly date, string company =
      "Fixture Company", string location = "Kolkata", string mail =
      "hr@example.test")
27  public static async Task RunAsync(int? smtpPort)
110  private static async Task VerifySqlAsync(string connection,
      ScrapedPostWindow window, IEmailDraftPlanner planner, int? port)
251  private sealed class TestFactory(DbContextOptions<JobDbContext>
      options) : IDbContextFactory<JobDbContext>
256  public string? Resolve(string? name)
257  public Task<string> SaveAsync(Stream stream, string originalName,
      CancellationToken cancellationToken)
258  public void Delete(string? generatedName)
264  protected override async Task<HttpResponseMessage>
      SendAsync(HttpRequestMessage request, CancellationToken ct)
```

### Pages/_ViewImports.cshtml

Import Razor Page helpers. Applied during account page compilation. Removing tag helpers can break field binding and form generation.

### Pages/_ViewStart.cshtml

Choose account layout. Runs before Razor Page views. An incorrect layout path breaks account page rendering.

### Pages/Account/Denied.cshtml

Show access denial. Target of the access denied route. Missing page leaves denied users without guidance.

### Pages/Account/Login.cshtml

Collect sign-in credentials. Renders inputs on account navigation. Check validation and antiforgery after changes.

### Pages/Account/Login.cshtml.cs

Authenticate a password. POST returns the form on failure and local dashboard redirect on success. Preserve lockout on failure.

**Types** — LoginModel, LoginInput.



```text
9  public sealed class LoginModel(SignInManager<IdentityUser> signIn) :
      PageModel
18  public async Task<IActionResult> OnPostAsync()
```

### Pages/Account/Logout.cshtml

Confirm sign-out. Displays a POST form and reminder about continued automation. Keep GET side-effect free.

### Pages/Account/Logout.cshtml.cs

Clear the login session. POST signs out and redirects to login. Worker consent is separate from login state.

**Types** — LogoutModel.



```text
10  public sealed class LogoutModel(SignInManager<IdentityUser> signIn) :
      PageModel
12  public async Task<IActionResult> OnPostAsync()
```

### Pages/Account/Register.cshtml

Collect registration fields. Displays form and validation. Renaming bound fields without updating the model breaks registration.

### Pages/Account/Register.cshtml.cs

Create and sign in a local user. Handles registration POST. Returns validation page or redirect to profile. Keep Identity policy errors visible.

**Types** — RegisterModel, RegisterInput.



```text
9  public sealed class RegisterModel(UserManager<IdentityUser> users,
      SignInManager<IdentityUser> signIn) : PageModel
19  public async Task<IActionResult> OnPostAsync()
```

### Pages/Shared/_AccountLayout.cshtml

Render account page shell. Wraps the account forms separately from interactive components. Keep accessible form navigation when editing.

### Properties/launchSettings.json

Launch local HTTP profile. Applies to local launches. Changes affect URL, browser and environment selection. Published IIS uses separate settings.

### wwwroot/favicon.ico

Identify browser tab. Requested as a static asset. A missing icon affects branding only. Binary content excluded.

### wwwroot/css/site.css

Style forms, lists and responsive layout. Browser loads it from /css/site.css. Selector changes can affect keyboard focus, narrow screens and table readability.

### ../database/InitialSqlServer.sql

Provision migrated SQL schema. DBA alternative to EF update. Regenerate after migrations. Stale scripts produce missing columns for new installations.

### ../database/JobsScrapData.sql

Inspect and seed vacancies. Manual SSMS operation. It includes an actual insert. Repeating it creates copies that must be deduplicated.

### ../verification/RESULTS.md

Historical verification record. Read for prior observations only. The previous no-migration conclusion cannot describe all later schema changes.

### ../verification/verify_browser.py

Exercise published UI. Starts a disposable browser scenario and inspects pages. Changing form names or routes can invalidate selectors. No normal host dependency.



```text
14  def check(cond, label):
17  def eventually(predicate, timeout=45):
22  def register(page, email):
31  def go(page, name):
34  def snap(page, name, out):
37  def browser_checks(smtp, cert):
41  def conn(db=DB):
43  def query(sql,args=()):
140  def main():
```

### ../verification/verify_email_agent.py

Inspect SMTP messages locally. Creates a loopback receiver and runs the verification switch. Removing it loses the external MIME and TLS checks.

**Types** — Fixture.



```text
15  def check(test, message):
21  def reply(self, message):
25  def handle(self):
84  def main():
```



# 6. Startup, routing and lifetimes

```text
Program.cs
  +-- --verify-email-agent? -> fixture checks -> exit
  +-- normal host
       -> configuration -> services -> validate SMTP profiles
       -> key folder and prompt setup -> Build
       -> middleware and endpoints -> Run
             +-> workers recover and poll
             +-> requests authenticate -> route -> render
```

1. The verification switch branches before web startup. An optional --smtp-fixture-port points at a local receiver. Normal startup uses WebApplication.CreateBuilder and the current content root.
2. Register interactive components, Razor Pages, cascading authentication state, a revalidating provider, Identity and authorization. Read DefaultConnection. A missing key throws. UseSqlServer registers how to create contexts. It neither migrates the schema nor proves the server is reachable.
3. Register scoped workspaces, stores, AutomationCycle, TestEmailService and the application provider. A scope groups related service instances. A Blazor scope may last a circuit, so stores open short-lived contexts per operation.
4. Singletons include storage, sender access, SMTP transport, throttle, WorkerState, mail and Gemini settings, prompt and date window. A typed HttpClient supplies the planner. The SMTP profile list requires unique IDs, nonblank labels and hosts, and ports from 1 to 65535. Bad settings or an unreadable prompt can stop startup.
5. Set up the App_Data/keys directory and Data Protection. Build the host. Outside Development, exceptions route to /error. Static files and mapped assets, authentication, authorization and antiforgery are configured before endpoint execution. Program maps Razor Pages, interactive components and two authorized GET endpoints.
6. Run starts hosted services and HTTP handling. App.razor renders a connecting message and loads the Blazor script. Routes disables prerendering for workspace pages. AuthorizeRouteView selects MainLayout and handles unauthenticated navigation. Focus moves to the page heading. Account pages use their own layout.

|Route|Handler and effect|
|---|---|
|/Account/Register, /Account/Login, /Account/Logout, /Account/Denied|Razor Pages. Logout uses POST.|
|/ and /profile|Dashboard and private profile editor.|
|/preferences and /email-settings|Rules, permissions, sender and test email.|
|/matches or /jobs, /history|Verified matches and activity history.|
|/resume/{ownerId}|Compare signed-in ID, resolve file, return PDF or DOCX download.|
|/application-email/{id:int}|Load owner record including job, compose plain text only when the notice is available. Opening it never sends.|
|/error|Production error component.|

Both private downloads use no-store and nosniff headers. Wrong owner or missing data returns 404 after authentication. Anonymous requests are subject to the authentication challenge.

# 7. Database and relationships

## Entity relationship diagram

```text
AspNetRoles 1----* AspNetRoleClaims
     1
     * AspNetUserRoles *----1 AspNetUsers
                                  | 1
            +---------------------+-------------------+
            |                     |                   |
            *                     0..1                *
    AspNetUserClaims           Profiles              Jobs
    AspNetUserLogins           Preferences            | 1
    AspNetUserTokens           SenderAccounts         |
                                                      *
AspNetUsers 1---------------------------------* Applications

JobsScrapData.id .... Jobs.ScrapDataId  (logical link)
__EFMigrationsHistory                    (independent)
```

Read each grouped child separately. A user can have many jobs. Jobs.OwnerId is nullable. Current email jobs require an owner. Applications links a user to a job. SQL enforces each FK separately, so code must also verify that both owners agree. Deleting a catalog row does not cascade to history. The live join and MatchesCatalog detect missing or changed evidence.

## Schema history and queries

JobDbContext derives its Identity mappings from the framework and adds six application sets. OnModelCreating maps posted_date to date, fixes lengths and decimal precision, and specifies unique indexes, checks and delete behavior. No application-defined stored procedures were found. EF uses LINQ, tracked writes, ExecuteUpdateAsync and ExecuteDeleteAsync. The SQL script uses conditional DDL and migration bookkeeping.

|Migration|Effect and maintenance concern|
|---|---|
|20261213072429_InitialSqlServer|Creates Identity and application tables, original daily check 1–30 and indexes.|
|20261213085237_LimitDailyMailToTen|First lowers existing limits above ten to ten. Replaces the check with 1–10. Down restores the range without restoring prior values.|
|20261216184351_UseLocation|Adds UseLocation default false. Down drops the column and its saved values.|

The idempotent script tests migration history. A manually changed schema can still disagree with it. Compare history and constraints before an upgrade. These read-only examples use SQL Server syntax.

```sql
SELECT MigrationId, ProductVersion
FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;

SELECT name, definition FROM sys.check_constraints
WHERE parent_object_id = OBJECT_ID('dbo.Preferences');

DECLARE @today date = CONVERT(date,
    SYSDATETIMEOFFSET() AT TIME ZONE 'India Standard Time');
SELECT id, posted_date, LEN([text]) AS PostLength
FROM dbo.JobsScrapData
WHERE posted_date BETWEEN DATEADD(day,-21,@today) AND @today
ORDER BY posted_date DESC, id;

SELECT Mode, Status, COUNT(*) AS RowCount,
       COUNT(ReservedUtc) AS Reservations, COUNT(SentUtc) AS Accepted
FROM dbo.Applications GROUP BY Mode, Status;
```

Use the date example only with the default catalog zone. The last query is an operator aggregate across users. For a dashboard investigation scope it to a user and the appropriate UTC range. No address or letter is needed.

## SQL dictionary

The following is the final schema from database/InitialSqlServer.sql including later ALTER statements. Samples show selected fictional fields, not runnable inserts. Identity examples illustrate capacity of the schema. Identity columns generate numbers. Other columns have no SQL default unless shown. NULL permits missing data. Each primary key supplies a unique index. Additional indexes are listed separately. CASCADE removes dependent rows on parent deletion. NO ACTION prevents deletion while referenced.

**WorkArrangement** — 0 = Unknown, 1 = OnSite, 2 = Hybrid, 3 = Remote.

**EmploymentType** — 0 = Unknown, 1 = FullTime, 2 = PartTime, 3 = Contract, 4 = Internship.

**ExperienceLevel** — 0 = Unknown, 1 = Entry, 2 = Junior, 3 = Mid, 4 = Senior.

**ApplicationStatus** — 0 = Pending, 1 = Submitting, 2 = Submitted, 3 = Skipped, 4 = Failed, 5 = NeedsAttention.

**SubmissionMode** — 0 = Simulated, 1 = Real.

**ApplicationEmailStatus** — 0 = NotQueued, 1 = AwaitingOutcome, 2 = Pending, 3 = Sending, 4 = Sent, 5 = Previewed, 6 = Failed, 7 = NeedsAttention.

### __EFMigrationsHistory

EF upgrade ledger. One row per applied migration.

|Column|SQL type|Nullability and generation|
|---|---|---|
|MigrationId|nvarchar(150)|NOT NULL|
|ProductVersion|nvarchar(32)|NOT NULL|

- PK___EFMigrationsHistory PRIMARY KEY (MigrationId)

**Example** — MigrationId=20261216184351_UseLocation, ProductVersion=10.0.16.

### AspNetRoles

Identity role definitions. No role administration UI identified.

|Column|SQL type|Nullability and generation|
|---|---|---|
|Id|nvarchar(450)|NOT NULL|
|Name|nvarchar(256)|NULL|
|NormalizedName|nvarchar(256)|NULL|
|ConcurrencyStamp|nvarchar(max)|NULL|

- PK_AspNetRoles PRIMARY KEY (Id)
- UNIQUE INDEX RoleNameIndex ON AspNetRoles (NormalizedName) WHERE NormalizedName IS NOT NULL

**Example** — Id=R1, Name=Reviewer, NormalizedName=REVIEWER.

### AspNetUsers

Account identifiers, sign-in hash, stamps and lockout state. Separate from profile contacts.

|Column|SQL type|Nullability and generation|
|---|---|---|
|Id|nvarchar(450)|NOT NULL|
|UserName|nvarchar(256)|NULL|
|NormalizedUserName|nvarchar(256)|NULL|
|Email|nvarchar(256)|NULL|
|NormalizedEmail|nvarchar(256)|NULL|
|EmailConfirmed|bit|NOT NULL|
|PasswordHash|nvarchar(max)|NULL|
|SecurityStamp|nvarchar(max)|NULL|
|ConcurrencyStamp|nvarchar(max)|NULL|
|PhoneNumber|nvarchar(max)|NULL|
|PhoneNumberConfirmed|bit|NOT NULL|
|TwoFactorEnabled|bit|NOT NULL|
|LockoutEnd|datetimeoffset|NULL|
|LockoutEnabled|bit|NOT NULL|
|AccessFailedCount|int|NOT NULL|

- PK_AspNetUsers PRIMARY KEY (Id)
- INDEX EmailIndex ON AspNetUsers (NormalizedEmail)
- UNIQUE INDEX UserNameIndex ON AspNetUsers (NormalizedUserName) WHERE NormalizedUserName IS NOT NULL

**Example** — Id=U1, UserName=alex@example.test, EmailConfirmed=0.

### AspNetRoleClaims

Permissions or facts associated with a role.

|Column|SQL type|Nullability and generation|
|---|---|---|
|Id|int|NOT NULL IDENTITY|
|RoleId|nvarchar(450)|NOT NULL|
|ClaimType|nvarchar(max)|NULL|
|ClaimValue|nvarchar(max)|NULL|

- PK_AspNetRoleClaims PRIMARY KEY (Id)
- FK_AspNetRoleClaims_AspNetRoles_RoleId FOREIGN KEY (RoleId) REFERENCES AspNetRoles (Id) ON DELETE CASCADE
- INDEX IX_AspNetRoleClaims_RoleId ON AspNetRoleClaims (RoleId)

**Example** — Id=1, RoleId=R1, ClaimType=section, ClaimValue=demo.

### AspNetUserClaims

Individual user claim values.

|Column|SQL type|Nullability and generation|
|---|---|---|
|Id|int|NOT NULL IDENTITY|
|UserId|nvarchar(450)|NOT NULL|
|ClaimType|nvarchar(max)|NULL|
|ClaimValue|nvarchar(max)|NULL|

- PK_AspNetUserClaims PRIMARY KEY (Id)
- FK_AspNetUserClaims_AspNetUsers_UserId FOREIGN KEY (UserId) REFERENCES AspNetUsers (Id) ON DELETE CASCADE
- INDEX IX_AspNetUserClaims_UserId ON AspNetUserClaims (UserId)

**Example** — Id=2, UserId=U1, ClaimType=locale, ClaimValue=en.

### AspNetUserLogins

External login bindings supported by the Identity schema. No external login flow identified.

|Column|SQL type|Nullability and generation|
|---|---|---|
|LoginProvider|nvarchar(450)|NOT NULL|
|ProviderKey|nvarchar(450)|NOT NULL|
|ProviderDisplayName|nvarchar(max)|NULL|
|UserId|nvarchar(450)|NOT NULL|

- PK_AspNetUserLogins PRIMARY KEY (LoginProvider, ProviderKey)
- FK_AspNetUserLogins_AspNetUsers_UserId FOREIGN KEY (UserId) REFERENCES AspNetUsers (Id) ON DELETE CASCADE
- INDEX IX_AspNetUserLogins_UserId ON AspNetUserLogins (UserId)

**Example** — LoginProvider=Demo, ProviderKey=demo1, UserId=U1.

### AspNetUserRoles

Many-to-many role membership.

|Column|SQL type|Nullability and generation|
|---|---|---|
|UserId|nvarchar(450)|NOT NULL|
|RoleId|nvarchar(450)|NOT NULL|

- PK_AspNetUserRoles PRIMARY KEY (UserId, RoleId)
- FK_AspNetUserRoles_AspNetRoles_RoleId FOREIGN KEY (RoleId) REFERENCES AspNetRoles (Id) ON DELETE CASCADE
- FK_AspNetUserRoles_AspNetUsers_UserId FOREIGN KEY (UserId) REFERENCES AspNetUsers (Id) ON DELETE CASCADE
- INDEX IX_AspNetUserRoles_RoleId ON AspNetUserRoles (RoleId)

**Example** — UserId=U1, RoleId=R1.

### AspNetUserTokens

Provider token storage. This is separate from SMTP passwords.

|Column|SQL type|Nullability and generation|
|---|---|---|
|UserId|nvarchar(450)|NOT NULL|
|LoginProvider|nvarchar(450)|NOT NULL|
|Name|nvarchar(450)|NOT NULL|
|Value|nvarchar(max)|NULL|

- PK_AspNetUserTokens PRIMARY KEY (UserId, LoginProvider, Name)
- FK_AspNetUserTokens_AspNetUsers_UserId FOREIGN KEY (UserId) REFERENCES AspNetUsers (Id) ON DELETE CASCADE

**Example** — UserId=U1, LoginProvider=Demo, Name=Example, Value=NULL.

### JobsScrapData

Shared vacancy text and single contact. The operator supplies the date, raw post and mailbox.

|Column|SQL type|Nullability and generation|
|---|---|---|
|id|int|NOT NULL IDENTITY|
|posted_date|date|NOT NULL|
|text|nvarchar(max)|NOT NULL|
|mail|nvarchar(255)|NOT NULL|

- PK_JobsScrapData PRIMARY KEY (id)
- INDEX IX_JobsScrapData_posted_date ON JobsScrapData (posted_date)

**Example** — id=21, posted_date=2026-12-17, text=Cedar Labs hiring Junior Developer in Kolkata, mail=hiring@example.test.

### Jobs

Per-owner, per-mode snapshot. Description retains source text. Metadata is updated after analysis. Some legacy structured fields are not populated by ApplyMetadata.

|Column|SQL type|Nullability and generation|
|---|---|---|
|Id|int|NOT NULL IDENTITY|
|Source|nvarchar(50)|NOT NULL|
|OwnerId|nvarchar(450)|NULL|
|PostedDate|date|NULL|
|ScrapDataId|int|NULL|
|HrEmail|nvarchar(max)|NOT NULL|
|ExternalId|nvarchar(128)|NOT NULL|
|Employer|nvarchar(max)|NOT NULL|
|Title|nvarchar(max)|NOT NULL|
|Location|nvarchar(max)|NOT NULL|
|Arrangement|int|NOT NULL|
|RemoteCountries|nvarchar(max)|NOT NULL|
|Employment|int|NOT NULL|
|Level|int|NOT NULL|
|MinimumYears|decimal(6,2)|NULL|
|Skills|nvarchar(max)|NOT NULL|
|Description|nvarchar(max)|NOT NULL|
|ApplicationUrl|nvarchar(max)|NOT NULL|
|IsOpen|bit|NOT NULL|
|CreatedUtc|datetime2|NOT NULL|
|UpdatedUtc|datetime2|NOT NULL|
|Mode|int|NOT NULL|

- PK_Jobs PRIMARY KEY (Id)
- FK_Jobs_AspNetUsers_OwnerId FOREIGN KEY (OwnerId) REFERENCES AspNetUsers (Id) ON DELETE NO ACTION
- INDEX IX_Jobs_OwnerId_IsOpen ON Jobs (OwnerId, IsOpen)
- UNIQUE INDEX IX_Jobs_OwnerId_ScrapDataId_Mode ON Jobs (OwnerId, ScrapDataId, Mode) WHERE OwnerId IS NOT NULL AND ScrapDataId IS NOT NULL
- UNIQUE INDEX IX_Jobs_Source_ExternalId ON Jobs (Source, ExternalId)
- INDEX IX_Jobs_Source_IsOpen ON Jobs (Source, IsOpen)

**Example** — Id=31, OwnerId=U1, ScrapDataId=21, Source=scraped-email, Mode=0, Employer=Cedar Labs.

### Profiles

Candidate facts and generated filename. File contents live on disk.

|Column|SQL type|Nullability and generation|
|---|---|---|
|UserId|nvarchar(450)|NOT NULL|
|FirstName|nvarchar(max)|NOT NULL|
|LastName|nvarchar(max)|NOT NULL|
|Email|nvarchar(max)|NOT NULL|
|Phone|nvarchar(max)|NOT NULL|
|Skills|nvarchar(max)|NOT NULL|
|YearsExperience|decimal(6,2)|NOT NULL|
|ScreeningAnswers|nvarchar(max)|NOT NULL|
|ResumeFile|nvarchar(max)|NULL|
|CreatedUtc|datetime2|NOT NULL|
|UpdatedUtc|datetime2|NOT NULL|

- PK_Profiles PRIMARY KEY (UserId)
- FK_Profiles_AspNetUsers_UserId FOREIGN KEY (UserId) REFERENCES AspNetUsers (Id) ON DELETE CASCADE

**Example** — UserId=U1, FirstName=Alex, LastName=Example, Skills=C#, YearsExperience=2.00.

### Preferences

Rules and consent. Application defaults include DailyLimit 2 and both automatic and real flags off.

|Column|SQL type|Nullability and generation|
|---|---|---|
|UserId|nvarchar(450)|NOT NULL|
|Titles|nvarchar(max)|NOT NULL|
|Locations|nvarchar(max)|NOT NULL|
|Arrangement|int|NOT NULL|
|RemoteCountry|nvarchar(max)|NOT NULL|
|Employment|int|NOT NULL|
|Level|int|NOT NULL|
|DailyLimit|int|NOT NULL|
|TimeZoneId|nvarchar(max)|NOT NULL|
|AutoApplyEnabled|bit|NOT NULL|
|AllowRealSubmissions|bit|NOT NULL|
|CreatedUtc|datetime2|NOT NULL|
|UpdatedUtc|datetime2|NOT NULL|
|UseLocation|bit|NOT NULL DEFAULT 0|

- PK_Preferences PRIMARY KEY (UserId)
- CK_Preferences_DailyLimit CHECK (DailyLimit BETWEEN 1 AND 10)
- FK_Preferences_AspNetUsers_UserId FOREIGN KEY (UserId) REFERENCES AspNetUsers (Id) ON DELETE CASCADE
- INDEX IX_Preferences_AutoApplyEnabled ON Preferences (AutoApplyEnabled)

**Example** — UserId=U1, Titles=Developer, Locations=Kolkata, UseLocation=1, DailyLimit=2, AutoApplyEnabled=1, AllowRealSubmissions=0.

### SenderAccounts

One connected address and protected password per owner. TransportId maps to configured profile ID.

|Column|SQL type|Nullability and generation|
|---|---|---|
|UserId|nvarchar(450)|NOT NULL|
|TransportId|nvarchar(max)|NOT NULL|
|Address|nvarchar(max)|NOT NULL|
|ProtectedPassword|nvarchar(max)|NOT NULL|
|UpdatedUtc|datetime2|NOT NULL|

- PK_SenderAccounts PRIMARY KEY (UserId)
- FK_SenderAccounts_AspNetUsers_UserId FOREIGN KEY (UserId) REFERENCES AspNetUsers (Id) ON DELETE CASCADE

**Example** — UserId=U1, TransportId=gmail, Address=alex@example.test, ProtectedPassword=[protected].

### Applications

Current decision, reservation, attempted fields and independent owner outcome. Updated in place. This is not an append-only event log.

|Column|SQL type|Nullability and generation|
|---|---|---|
|Id|int|NOT NULL IDENTITY|
|UserId|nvarchar(450)|NOT NULL|
|JobPostingId|int|NOT NULL|
|Status|int|NOT NULL|
|Mode|int|NOT NULL|
|Reason|nvarchar(max)|NOT NULL|
|ConfirmationId|nvarchar(max)|NULL|
|AttemptKey|nvarchar(max)|NULL|
|ReservedUtc|datetime2|NULL|
|EmailStatus|int|NOT NULL|
|EmailRecipient|nvarchar(max)|NOT NULL|
|RecruiterEmail|nvarchar(max)|NOT NULL|
|RecipientRoleKey|nvarchar(64)|NULL|
|SentUtc|datetime2|NULL|
|EmailCompany|nvarchar(max)|NOT NULL|
|EmailRole|nvarchar(max)|NOT NULL|
|EmailApplyUrl|nvarchar(max)|NOT NULL|
|EmailInformation|nvarchar(max)|NOT NULL|
|SenderVersion|datetime2|NULL|
|AnalysisKey|nvarchar(max)|NOT NULL|
|EmailProcessedUtc|datetime2|NULL|
|EmailDeliveryNote|nvarchar(max)|NOT NULL|
|CreatedUtc|datetime2|NOT NULL|
|UpdatedUtc|datetime2|NOT NULL|

- PK_Applications PRIMARY KEY (Id)
- FK_Applications_AspNetUsers_UserId FOREIGN KEY (UserId) REFERENCES AspNetUsers (Id) ON DELETE CASCADE
- FK_Applications_Jobs_JobPostingId FOREIGN KEY (JobPostingId) REFERENCES Jobs (Id) ON DELETE NO ACTION
- INDEX IX_Applications_EmailStatus ON Applications (EmailStatus)
- INDEX IX_Applications_JobPostingId ON Applications (JobPostingId)
- INDEX IX_Applications_Status ON Applications (Status)
- UNIQUE INDEX IX_Applications_UserId_JobPostingId ON Applications (UserId, JobPostingId)
- UNIQUE INDEX IX_Applications_UserId_Mode_RecipientRoleKey ON Applications (UserId, Mode, RecipientRoleKey) WHERE RecipientRoleKey IS NOT NULL
- INDEX IX_Applications_UserId_ReservedUtc ON Applications (UserId, ReservedUtc)
- INDEX IX_Applications_UserId_SentUtc ON Applications (UserId, SentUtc)
- INDEX IX_Applications_UserId_UpdatedUtc ON Applications (UserId, UpdatedUtc)

**Example** — Id=41, UserId=U1, JobPostingId=31, Mode=0, Status=2, EmailStatus=5, SentUtc=NULL.



# 8. Candidate onboarding

1. Register with a unique email and matching password confirmation. RegisterModel checks the form, then UserManager.CreateAsync applies Identity policy. Email is the username. The registration field allows 10–128 characters for the password. On success a nonpersistent session begins and redirects to /profile.
2. LoginModel calls PasswordSignInAsync with lockoutOnFailure enabled. Successful login redirects to /. Logout signs out and returns to login. Account confirmation is disabled.
3. On Profile enter first and last names (100 characters each), contact email (255), phone (50), comma-separated skills (2000) and years (0–80). Example skills are C#, SQL. ScreeningAnswers accepts up to 16000 characters. Use unique, case-sensitive key=value lines such as availability=Two weeks. They do not enter the Gemini evidence.
4. Select a PDF or DOCX up to 5 MiB. SaveProfileAsync validates the object, parses answers and requires a nonempty skill list. ResumeStorage validates a buffered file and writes a generated name. SQL stores that name. No new upload keeps the old file. Failed database saves trigger cleanup of the new file. Older replacements remain for manual cleanup.
5. Save Preferences. Enter at least one title, select work arrangement, employment and level, and optionally specify locations. Each comma-separated title or location list is limited to 1000 characters. Unknown enum choices fail. With UseLocation enabled, enter at least one location. A blank advertised location fails. With it disabled the saved list is ignored. RemoteCountry is retained but unused.
6. Choose 1–10 daily attempts, initially 2, and a valid time zone, initially Asia/Kolkata. DayBounds verifies the zone. The catalog zone is configured separately. A preference change updates UpdatedUtc so cached skips can be reconsidered.
7. For previews leave real submissions unchecked. For mail, configure a sender on Email settings as described in chapter 11. The login address, profile signature address, sending address and recruiter destination can be different.
8. Check automatic submissions and save. RequireReadyAsync checks profile and a resolvable file. It does not guarantee a working API key or sender. The dashboard can pause or resume existing preferences. Pause before editing real settings. A request already handed to SMTP cannot be recalled.

OwnedPage.OwnerAsync obtains the owner from the authenticated principal on each operation. Profile and preference reads load saved values through CandidateWorkspace and WorkspaceStore. The form never supplies its own trusted account ID.

# 9. From vacancy to application

## Processing flow

```text
Cycle -> enabled user -> profile and settings available?
                          | no -> next user
                          v yes
          real mode with no slot? -> yes -> next user
                          |
                 refresh owner jobs
                          |
             retryable candidate and local fit?
              no -> ignore or note reason
                          | yes
             resume, consent and room?
              no -> skipped or pending
                          | yes
              Gemini analysis -> local rules
              mismatch -> record decision
                          | match
              draft -> validate -> serializable claim
              stale, duplicate or full -> no send
                          | claimed
              last live check -> unsafe -> release
                          | safe
                 preview or SMTP attempt
                          |
              save outcome -> queue owner notice
                          |
       real attempt -> next user / preview -> next job
```

## Sequence diagram

```text
Worker      Cycle       Store / SQL       Provider     Gemini    SMTP
  |--run----->|              |                 |          |        |
  |           |--owners----->|                 |          |        |
  |           |--jobs------->|                 |          |        |
  |           |<-snapshots---|                 |          |        |
  |           |--retry?----->|                 |          |        |
  |           |--prepare---------------------->|--check-->|        |
  |           |                                |<--facts--|        |
  |           |                                |--draft-->|        |
  |           |<----------validated letter-----|<--JSON---|        |
  |           |--claim------>| commit          |          |        |
  |           |--recheck--->|                 |          |        |
  |           |--submit----------------------->|--real only------->|
  |           |<-------------------------------|<--accept/error----|
  |           |--complete--->| pending notice  |                   |
Notice worker |              |                 |                   |
  |--claim pending---------->|                 |                   |
  |--real outcome to original sender------------------------------>|
  |--save notice status----->|                                     |
```

## Follow one record in the debugger

1. **Select.** AutoApplyWorker.ExecuteAsync creates a scope. AutomationCycle.RunAsync obtains enabled IDs from AutomationStore.EnabledUsersAsync. ProcessUserAsync reloads profile and preference. A real account without a free slot is bypassed before catalog work.
2. **Discover.** JobsAsync uses a serializable transaction and rechecks the preference version. It selects rows newest date first, then ascending ID. ScrapedPostWindow uses the configured catalog day. On 17 December, 26 November through 17 December are included. Earlier and future dates are excluded.
3. **Validate.** EmailJobRules.Valid requires nonblank text of 20–15000 trimmed characters and a single address up to 255 characters. SingleAddress rejects control characters in the trimmed value, lists and display-name wrappers. Invalid catalog rows can disappear before an application row exists. Parsing cannot confirm ownership or deliverability.
4. **Snapshot.** EmailJobRules.Snapshot creates an owner-specific scraped-email job in Simulated or Real mode. DuplicateKey hashes owner, normalized address, trimmed text and mode. JobsAsync reuses linked or identical rows, avoids reserved ones, refreshes changed unreserved facts and closes stale unreserved jobs. A snapshot initially has placeholder metadata.
5. **Avoid repeats.** ProcessJobAsync and IsRetryableAsync allow a new record or unreserved Pending/Skipped. A key includes job, profile and preference timestamps and planner version. A definitive unchanged skip can be cached. Temporary AI failures whose reason starts with AI draft unavailable wait five minutes.
6. **Screen.** Reject verifies source, owner, linkage, open state and mode. The post must mention a target title and at least one saved skill using escaped, case-insensitive term boundaries. A missing file causes a skip. No room gives a waiting result where processing reaches that check.
7. **Prepare.** EmailApplicationProvider.PrepareAsync reloads permissions, connects the sender in real mode, checks the planner and calls AnalyzeAsync. The local evaluator checks the response. A mismatch stops before drafting. A real destination ending in .test or .invalid is blocked here after analysis. DraftAsync prepares From, To, Subject, Body and Analysis fields. No HR mail has been sent.
8. **Reserve.** ClaimAsync starts a serializable transaction. It rechecks enabled status, versions, mode, live catalog, local rules, sender, file, metadata and location. RecipientRoleKey hashes trimmed uppercase mailbox, company and role. Another attempt for that key, user and mode is rejected even if the ad changed. Capacity is checked again.
9. **Commit.** The record receives Submitting, ReservedUtc, an attempt GUID, a match key, sender version, destination and message snapshot. EmailStatus becomes AwaitingOutcome. Commit precedes external I/O. A unique index backs up the application checks. The attempt key cannot make SMTP exactly-once.
10. **Send or release.** StillEnabledAsync checks current data again. A known pre-send change releases the reservation, key and private payload. SubmitAsync returns a preview confirmation locally or rechecks sender, file and recipient and calls the transport. The network call happens outside the SQL transaction.
11. **Finish.** CompleteAsync updates only a still-Submitting record. It records reason and confirmation, stamps SentUtc for real acceptance, and queues an outcome if the attempt was retained. A released slot has NotQueued. Cancellation is observed after saving the outcome where possible.
12. **Continue.** A retained real attempt stops this user's loop for that cycle. A preview can continue through additional jobs while room remains. No process promises to reach the limit. No eligible ads, outages, spacing or pauses can reduce the total.

**Decision example.** Two ads share a recruiter, company and title but use different wording. Text hashes differ, so analysis may run twice. Once the first role is reserved, the second claim is blocked by the role key. The same employer using another mailbox may evade this rule. A preview does not permanently disqualify a real attempt because mode participates in deduplication.

# 10. Gemini integration

## Two different requests

GeminiPrompt reads prompt.txt once at startup, splits [ANALYZE] and [DRAFT], and computes a SHA-256 version. Keep both sections and restart after edits. The model name plus prompt version participates in retry decisions. GeminiDraftPlanner.IsConfigured checks for a nonempty API key and a model name beginning with gemini- followed by permitted letters, numbers, dots or hyphens. This check does not contact Google.

GeminiDraftPlanner posts to `https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent` with x-goog-api-key, a system instruction, a JSON evidence string in user content, and a response schema. Redirects are disabled. The client timeout is 45 seconds per request. Analysis sends the post with conventional email patterns replaced, matching skills, years, target titles, arrangement, employment and level. Location preferences stay local. The résumé, screening answers, sender password and profile contact fields are omitted. Other personal data embedded in a post can survive redaction.

**Fictional analysis evidence** (pretty-printed inner JSON, with a short post).

```json
{
  "post": "Cedar Labs hiring Junior Developer in Kolkata. OnSite FullTime. C# required, minimum two years. Apply by email [recruitment email removed].",
  "matchedSkills": ["C#"],
  "yearsExperience": 2,
  "preferences": {
    "Titles": "Developer", "arrangement": "OnSite",
    "employment": "FullTime", "level": "Junior"
  }
}
```

**Fictional response content**

```json
{
  "decision": "match", "reason": "suitable",
  "company": "Cedar Labs", "title": "Junior Developer",
  "location": "Kolkata", "applyUrl": "",
  "arrangement": "OnSite", "employment": "FullTime",
  "level": "Junior", "minimumYears": 2,
  "remoteCountries": [], "requiredSkills": ["C#"]
}
```

GenerateAsync requires successful HTTP status, exactly one candidate and finishReason STOP. It joins text parts excluding thought parts, rejects content over 30000 characters, checks required non-null properties and deserializes camel-case fields. Missing, blocked or malformed data stops preparation.

Evaluate accepts match, not_match or uncertain. Only match continues. It looks up literal company, title, location and URL in the post, checks title containment and optional location, requires matching known work arrangement, employment and level, and requires minimum years between zero and the candidate's experience. It selects up to 12 distinct matching skills. PublicApplyUrl accepts absolute HTTP(S) links without embedded user information. A valid URL can still lead to an untrustworthy site.

**Partially Implemented.** The model is asked to identify explicit email invitations and reject uncertain requirements or instructions hidden in posts. Local checks do not independently prove every claim. One matching skill passes even when others are required. RemoteCountries and RequiredSkills arrays are requested without full enforcement. The extracted title check uses substring matching after the initial whole-term screen.

DraftAsync sends verified company and title, selected skills and years. The second response should resemble the following.

```json
{
  "subject": "Application for {{JobTitle}}",
  "body": "I am applying for {{JobTitle}} at {{CompanyName}}.\n\nI use {{Skills}} in my work and have {{Experience}} of professional experience."
}
```

Render requires the title token in the subject and all four tokens in the body. Generated subject and body limits are 250 and 6000 characters. Unknown placeholders, stray double braces, literal digits, @ and http outside tokens fail checks. Local substitution supplies facts. ApplicationLetter.Format appends the name, checks the final subject up to 998 characters, normalizes common greetings and closings, and adds the résumé note, thanks, name, email and phone. Zero experience has special wording. Exact style and truth of all generated prose remain unverified.

## Capacity and failures

One analyzed mismatch costs one request. An eligible draft usually costs two. For 100 analyzed vacancies and 12 drafts, budget for 112 calls before retries. Each request sets maxOutputTokens to 2000. This is a ceiling, not a measured bill. Estimate cost by multiplying measured input and output tokens separately by the corresponding model rates. There is no built-in billing report, token budget, adaptive quota manager or HTTP retry loop. Check [Google rate limits](https://ai.google.dev/gemini-api/docs/rate-limits) and [pricing](https://ai.google.dev/gemini-api/docs/pricing) for the active project and tier.

Configuration failures can be skipped immediately. HTTP, parsing and draft failures can reach the five-minute reconsideration path. A definitive eligibility skip uses the evidence key. Check the stored reason before assuming a rate limit. **Recommended Improvement** — record sanitized response categories and token counts, add bounded backoff for transient errors, and keep uncertain submissions out of retries.

# 11. Sending and testing email

SMTP transfers mail from the app to a mail server. A positive response means that server accepted the request. Delivery, spam placement, reading and hiring decisions are separate events.

|Message|Destination and behavior|Attachment|
|---|---|---|
|Simulated application|Local preview confirmation with PREVIEW- prefix, no HR SMTP.|File required but no transmission.|
|Real application|Jobs.HrEmail from the catalog, one address only.|Actual resume.pdf or resume.docx.|
|Test|Explicit address entered on Email settings. A real send with a test disclaimer.|Actual saved résumé.|
|Outcome|Real email jobs use the original connected mailbox for the owner. Simulated outcomes stay local.|No attachment. Prepared fields are included.|

## Connect a test mailbox

1. Use a dedicated account and a fictional file. Leave automation paused. The bundled profile uses smtp.gmail.com on port 587. Where eligible, enable two-step verification and create an app password following [Google's account instructions](https://support.google.com/accounts/answer/185833). Availability varies by policy. OAuth is **Not Implemented**.
2. Select the configured profile, enter the sending address and authorized app password, and save. SenderAccounts strips spaces for the gmail profile and protects the secret with a user-specific protector. Saving proves only that the values were stored. A summary does not return the secret.
3. Choose an inbox you control for the test. Verify the profile signature, recipient and file before clicking send. TestEmailService checks the profile, file and connection. It uses the shared local letter format. Compose uses the first safe saved title up to 150 characters or a generic position, the full saved skill list and local experience wording. A test does not require a Gemini match or HR consent and does not create an application reservation.
4. Allow at least 30 seconds between tests, up to five per hour per owner in one process. A reserved failed test can consume a throttle slot. Check the inbox and spam folder. Revoke a temporary app password at the provider and disconnect the saved account after testing.

SmtpEmailTransport constructs a plain-text MailMessage. It uses STARTTLS via EnableSsl=true with a linked 30-second cancellation timeout. Use a server supporting that connection method. The operator sets the host and port. Anonymous mode skips credentials in the transport and belongs only in a controlled fixture. A saved account still goes through input validation. No per-user arbitrary SMTP host field is exposed.

A rejected recipient produces Failed. Other ambiguous transport errors produce NeedsAttention. Check sender evidence before any manual action. There is no automatic resend after a possible handoff. The quota, spacing, single-address rule, reserved-role index and separate consent reduce repeated mail. They cannot establish that a post is legitimate. Use verified vacancies that explicitly invite email.

**Important configuration distinction.** Mail:Mode=Preview controls a fallback branch for other sources. Real scraped-email applications and their owner notices use the connected sender. To stop HR submissions, pause automation and clear real consent. A pending outcome may still be dispatched.

# 12. Workers, time and recovery

A background worker is code started by the web host without a browser request. Closing the browser ends UI updates and leaves the host running. Stopping the process, suspending the machine or idling the application pool stops processing. No independent scheduler wakes a stopped executable.

|Worker|Schedule|State and error handling|
|---|---|---|
|AutoApplyWorker|Runs an initial cycle, then PeriodicTimer. Default 30 seconds, clamped to 2–3600.|One async scope per cycle, first recovery, sequential users and jobs, WorkerState timing, error type logged on failure.|
|ApplicationEmailWorker|Initial dispatch then every three seconds. Up to 20 pending records by ID per batch.|Fresh contexts, conditional Pending to Sending update, separate notification status and processing timestamp.|

WorkerState is process memory. Its estimated next tick is not a delivery promise. A slow Gemini call can extend a cycle. Periodic work is awaited, so cycles in the same loop do not run concurrently. CancellationToken propagates shutdown to database and external calls. AutomationCycle attempts final persistence with CancellationToken.None after a possible send. A hard stop can still interrupt the write.

**Daily rule.** Rules.DayBounds returns two UTC boundaries for the candidate's local day. Start is inclusive and end exclusive. Invalid local midnight moves to the first valid minute and ambiguous midnight uses the earlier instant. Count all retained ReservedUtc values in this interval across modes. The separate catalog time zone controls vacancy dates.

**Spacing rule.** Real mode blocks another in-flight real submission. NextMailAsync takes the maximum of SentUtc or, when absent, ReservedUtc over retained real attempts. Add 24 hours divided by the limit, rounded up to a tick. With a limit of ten a 09:00 acceptance permits the next attempt at 11:24 at the earliest. With one, spacing is 24 hours even across midnight. A preview consumes the daily allowance without starting real-mail spacing.

**Restart.** AutomationStore.RecoverInterruptedAsync changes stranded Submitting to NeedsAttention and moves AwaitingOutcome to Pending. The outcome worker marks stranded Sending notices NeedsAttention. It checks the connected address and sender version against the claim before sending a real notice. A changed connection yields Failed. A transport exception can yield NeedsAttention. Neither recovery loop proves whether mail left the server.

**Operational risk.** Recovery scans shared states without a host lease. A second instance or overlapping recycle could classify another live instance's attempt as interrupted. Run one worker host and plan non-overlapping restarts. Use a lease or dedicated worker before scaling out.

# 13. Reading dashboard, matches and history

Dashboard.razor refreshes via a three-second timer. CandidateWorkspace requests WorkspaceStore.DashboardAsync for the signed-in ID. SQL aggregates and a recent list are returned as DashboardData. Worker timing comes from WorkerState.

|Value|Calculation|
|---|---|
|Profile complete|Profile row exists and the stored file resolves.|
|Preferences, enabled, real|Saved preference exists and its two flags. Missing flags display off.|
|HR emails sent today|Real, Submitted and non-null SentUtc in the user's day.|
|Total HR emails sent|Same successful real filter across all dates.|
|Previews today|Simulated Submitted scraped-email records with UpdatedUtc today.|
|Attempts used / limit|Reservations today in both modes divided visually by the saved cap. Remaining capacity is max(0, limit minus used).|
|TodaySubmitted|Additional DTO count for all Submitted rows updated today. It is broader than HR sends.|
|Next eligible mail|Computed real spacing time, moved to at least next midnight when capacity is exhausted.|
|Recent activity|Five owner rows ordered by descending UpdatedUtc then ID, with related job.|
|Worker indicator|Process-wide running, last-start and next-run values. No per-user queue position.|

**Example.** Two previews, a rejected real attempt and one accepted real attempt on the same day use four slots. With a limit of five there is at most one slot left. The HR count is one. A notice about the rejection does not change that number.

**Matches.** EmailJobStore.ListAsync joins owner records, jobs and catalog. It requires an open scraped-email job, reservation, non-Skipped status, current or legacy eligibility key or qualifying old timestamp evidence, current dates and equal source text and mailbox. Enabled location filtering narrows distinct stored locations before pagination. Results sort by posted date and ID descending in pages of ten. A failed reserved application may still be a verified match. A newly inserted vacancy may be absent until a reservation. MatchKey uses skills, years, titles, arrangement, employment and level. LegacyMatchKey includes geographic values. Filtering can hide prior attempts without erasing history.

**History.** HistoryAsync requires owner, job owner and source plus reservation, send, analysis-key or recognized legacy reason evidence. Some early skips seen on Dashboard are absent from this view. Search uses company, role or recruiter, preferring attempted snapshots. Results include sent, unsent, unknown, preview and state filters. Pages hold ten records. ApplicationTracking.DailyTotals groups accepted dates before search, includes the latest seven dates with zeros and retains older positive dates. HistoryTable shows UTC updates, acceptance, reason, mode, notification status and safe links. A filtered row count is not a lifetime count of applications delivered.

# 14. Configuration reference

Edit settings in the project directory or override them at deployment. Use double underscores in environment variables to express nesting. Standard host configuration includes base JSON, environment JSON, development user secrets, environment variables and command-line arguments. Later providers can override earlier ones. Restart after changing captured settings, prompt or transport profiles.

|Setting or file|Purpose and edit guidance|
|---|---|
|appsettings.json / ConnectionStrings:DefaultConnection|SQL Server connection. Override with ConnectionStrings__DefaultConnection for a dedicated database. No credential is reproduced here.|
|Automation:IntervalSeconds / CatalogTimeZoneId|Default 30 and Asia/Kolkata. Verify that the server recognizes the zone.|
|Gemini:Model / ApiKey|Configured model gemini-3.1-flash-lite. Supply Gemini__ApiKey externally. Model availability is unverified.|
|EmailDelivery:Profiles|Array of Id, Label, Host, Port and optional AllowAnonymous (false by default). Example override EmailDelivery__Profiles__0__Host. Preserve IDs when changing endpoints and review saved users first.|
|Mail:Mode, Host, Port, SenderAddress, Username, Password|Legacy outcome options. Preview, blank host and address, port 587 in base settings. Smtp branch needs valid settings. These are separate from connected accounts.|
|Logging:LogLevel|Default Information. Microsoft.AspNetCore, Microsoft.EntityFrameworkCore and System.Net.Http.HttpClient set to Warning in base JSON.|
|appsettings.Development.json|Sets default Information and ASP.NET Core Warning. Other base settings remain unless overridden.|
|AllowedHosts|Wildcard in base JSON. Restrict to deployed hostnames.|
|Properties/launchSettings.json|http project profile, launch browser and startup messages, Development, localhost port 5082. Local launch only.|
|JobSeekerAutoSource.csproj|Web SDK, framework, secrets ID, package versions, excludes App_Data and copies prompt.txt on build and publish when newer.|
|dotnet-tools.json|Project-root local EF tool manifest. Restore from that directory.|
|prompt.txt|Trusted server instructions, two sections. Restrict write access. Update schemas and tests together.|
|ASPNETCORE_ENVIRONMENT|Development locally, Production on server. Review launch-profile overrides.|
|JOBSEEKER_VERIFY_SQL, CHROME_PATH, SSL_CERT_FILE|Optional test connection, browser executable and test certificate bundle where supported. Keep fixture variables out of production.|

# 15. Security and privacy review

|Area|Implemented or partial protection|Recommended Improvement|
|---|---|---|
|Accounts|Identity salted password hashes, unique email policy, lockout threshold five failed sign-ins. No confirmed account requirement.|Require email ownership verification, recovery and MFA. Limit registration and login abuse.|
|Session|HttpOnly, SameSite Lax, SecurePolicy SameAsRequest. Security stamp rechecked every five minutes in an authenticated circuit.|Enforce HTTPS and secure cookies in production. Test proxy scheme handling.|
|Authorization|Server-derived owner and scoped queries, protected GET routes, antiforgery middleware.|Add cross-account regression tests for every new endpoint.|
|SQL|EF LINQ and typed writes. Migration SQL is fixed operator code.|Keep the runtime identity separate from schema administration. Parameterize any new raw SQL.|
|Key storage|Data Protection persists keys under App_Data/keys with application name JobSeekerAutoSource. Windows DPAPI protects keys. Unix folder permissions are restricted.|Restrict Windows ACLs, plan key recovery and protect non-Windows key material at rest. Verify identity changes in staging.|
|Sender|ProtectedPassword is reversible to send mail. User-specific purpose and no secret in the summary.|Prefer delegated OAuth where practical. Rotate exposed secrets and revoke at provider.|
|Uploads|Private GUID filenames, 5 MiB limit, PDF prefix %PDF- or ZIP entries [Content_Types].xml and word/document.xml for DOCX.|Add malware scanning, deeper content checks, storage quotas and old-file cleanup. Structure checks alone cannot prove safety.|
|Personal information|Private downloads and email redaction before analysis. SQL snapshots include addresses, letters, phone and recruiter details.|Encrypt storage and backups, limit operators, document retention and redact diagnostics.|
|Consent|Automation and real-send flags plus pre-send rechecks, test throttle and daily reservations.|Add audit history, a final optional review and a global emergency pause. Test mail needs independent controls.|
|Deletion|Disconnect removes the sender row. Restricted job relationships and retained files complicate erasure.|Build an authenticated deletion flow covering snapshots, orphan files, queued notices and backup expiration.|

**Not Implemented** — no complete account deletion UI, distributed request throttle, inbox verification or guaranteed sanitization of every free-text fact was identified. Operator-supplied posts remain untrusted. Never put mailbox secrets in screening answers. Never place a résumé under wwwroot.

Use [Microsoft's development secrets guidance](https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets?view=aspnetcore-10.0). User Secrets keeps development values outside the repository and is not an encrypted production vault. Prefer a managed secret service or protected deployment configuration in production.

# 16. Local installation and first preview

## Install and build on Windows

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) with ASP.NET Core runtime support. The inspected workstation reported SDK 11.0.101 and EF tool 10.0.16. The target remains net10.0. A newer SDK alone does not prove the .NET 10 runtime is present.
2. Install [SQL Server Developer or Express](https://www.microsoft.com/en-us/sql-server/sql-server-downloads) for development. Select Database Engine Services, assign a local SQL administrator and note the instance. Start the service. Install [SQL Server Management Studio](https://learn.microsoft.com/en-us/ssms/install/install) separately. In SSMS choose Database Engine and Windows Authentication and connect to localhost or your named instance.
3. Open PowerShell in the folder containing JobSeekerAutoSource.slnx. Retain the database and verification siblings. The following commands enter the project folder once.

```powershell
dotnet --list-sdks
dotnet --list-runtimes
dotnet restore .\JobSeekerAutoSource.slnx
Set-Location .\JobSeekerAutoSource
dotnet tool restore
dotnet ef --version
dotnet build --no-restore
dotnet run --no-build -- --verify-email-agent
```

The last command exercises fixtures. For an offline-only run start with JOBSEEKER_VERIFY_SQL unset and omit the SMTP fixture port. Expect a final success message. An SDK installation, package feed or local manifest problem should be fixed before migrating.

## Configure an isolated database

Use a new development database name. The following uses local Windows authentication. Replace localhost with your actual instance, for example .\SQLEXPRESS. TrustServerCertificate=True is for this local example only. Have the DBA create the empty database if your development account cannot create it.

```powershell
$db = 'Server=localhost;Database=JobSeekerAutoDev;' +
      'Integrated Security=True;TrustServerCertificate=True'
dotnet user-secrets set "ConnectionStrings:DefaultConnection" $db
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet ef dbcontext info
dotnet ef migrations list
# Confirm the target is the new development database.
dotnet ef database update
dotnet ef migrations list
dotnet ef migrations has-pending-model-changes
```

Do not proceed if dbcontext info shows a different database. Check environment overrides. For an existing database back up first and review the data change in chapter 7. Model drift and pending database migrations are different checks. For a DBA-managed install, select the intended database in SSMS and review database/InitialSqlServer.sql instead of applying the same work manually twice.

## Configure Gemini and start

Obtain an authorized key for a test project. Replace the placeholder privately, avoid storing it in shared shell history, and keep it out of screenshots. A missing key allows UI setup but blocks live analysis.

```powershell
dotnet user-secrets set "Gemini:ApiKey" "<TEST_KEY>"
dotnet run --launch-profile http
```

Browse to http://localhost:5082 on the development machine. Register, save the fictional profile, set the matching preferences from chapter 8, upload a harmless test résumé and leave real consent off. SMTP is optional for preview. For a real test addressed only to yourself use chapter 11.

## Insert one test vacancy

In SSMS verify the selected database is JobSeekerAutoDev. The supplied database/JobsScrapData.sql includes both a SELECT and an INSERT. Running the whole file inserts data. Alternatively use this isolated example once with the default catalog zone.

```sql
INSERT dbo.JobsScrapData (posted_date, [text], mail)
VALUES (CONVERT(date, SYSDATETIMEOFFSET()
        AT TIME ZONE 'India Standard Time'),
 N'Cedar Labs is hiring a Junior Developer in Kolkata.
 OnSite FullTime. Requires C# and minimum 2 years experience.
 Please apply by email to hiring@example.test.',
 N'hiring@example.test');
```

Set title Developer, C#, two years, Junior, FullTime and OnSite. Enable automatic submissions only. Wait for the worker plus API time. Review recent activity, History and Matches. A live model can return uncertain. A successful simulation has a preview ID and no real SentUtc. Pause after the test. Stop the host with Ctrl+C. Never copy test flags, fixture secrets or test rows into production.

# 17. Windows Server deployment

**Recommended Improvement — deployment runbook.** The repository supplies an ASP.NET Core project and SQL migrations. No deployed IIS configuration or verified production topology is implied.

|Approach|Advantage|Limitation|
|---|---|---|
|One IIS site and dedicated pool|Managed process activation, HTTPS bindings and Windows integration.|Idle timeout and recycling affect both workers and circuits.|
|Published Kestrel behind a reverse proxy with supervision|Explicit control over lifecycle and draining.|Requires an external supervisor, proxy setup, TLS and restart policy.|
|Dedicated worker plus web nodes|Independent scaling and failure isolation.|Not Implemented. Requires moving registrations and coordinating claims, keys and files.|

1. Provision supported Windows Server, IIS, management tools, WebSocket support and Application Initialization. Install the [.NET 10 Hosting Bundle](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/iis/hosting-bundle?view=aspnetcore-10.0) after IIS. If installed earlier, repair the bundle after enabling IIS. Restart services during a maintenance window.
2. Provision SQL Server and a dedicated database. Give the deployment principal migration permissions and grant the application identity only the required runtime access. Use a trusted server certificate and encrypted connection. Back up the database, key ring and résumés together. Verify restoration on an isolated host with outbound mail blocked.
3. From the project folder prepare versioned staging artifacts. Use a new staging path per release and compare the generated upgrade script with the target history.

```powershell
dotnet restore
dotnet tool restore
dotnet build -c Release --no-restore
dotnet publish -c Release --no-build -o ..\release\web
dotnet ef migrations script --idempotent -o ..\release\upgrade.sql
```

4. Review and apply upgrade.sql with the DBA against the intended database. Check all migration IDs and the daily constraint. The host does not migrate automatically. Review any data-lowering steps before approval.
5. Create a dedicated pool with No Managed Code and one worker process. Set a stable identity. Create a site pointed at the published web directory. Confirm web.config, the DLL, prompt.txt, static resources and environment configuration. Grant read access to the application and write access only where needed under App_Data. Keep the private directories across releases. A clean publish excludes them.
6. Set ASPNETCORE_ENVIRONMENT=Production, ConnectionStrings__DefaultConnection, Gemini__ApiKey, AllowedHosts and approved profile overrides in protected host configuration. Keep the key ring accessible to the correct identity. A changed DPAPI context can require sender reconnection.
7. Bind the intended HTTPS hostname and certificate. Enforce HTTP-to-HTTPS redirection and HSTS at the hosting layer after validating the site. Program.cs does not add those policies. Confirm WebSocket connections and authenticated downloads work through any proxy.
8. Configure site auto-start, pool start mode AlwaysRunning, application preload and an idle timeout of zero where permitted. Configure initialization and monitor an actual cycle after a cold restart. Review [IIS advanced hosting guidance](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/iis/advanced?view=aspnetcore-10.0). Avoid overlapping worker processes, including during recycling. Schedule a controlled drain and restart. Do not rely on an open browser.
9. Smoke-test in isolated staging with real sending disabled and outbound SMTP restricted. Inspect login, file read, worker timestamp, preview and counts. For production cutover account for existing enabled users and queued owner notices before starting. Release outbound access only after review.
10. Monitor process restarts, last successful cycle, SQL errors, queue age, NeedsAttention, Gemini quota, mail rejections, certificate expiry and disk space. Capture application logging through the host. Check Windows Event Viewer and IIS logs for startup issues. No durable application log file sink is configured in source.

**Rollback.** Pause submissions, drain in-flight work and stop the old process before starting another. Preserve the database and files. Restore a compatible release and review schema compatibility before any downgrade. Restoring an older database can lose deduplication evidence for mail already sent. Reconcile external attempts before allowing mail again. Test scheduled backup recovery regularly.

# 18. Verification and regression tests

## Reproduce the safe checks

Run the following in the project directory against a disposable local SQL Server. The database check creates a uniquely named JobSeekerVerify_ database and removes it during cleanup. It needs create/drop rights on that test instance. Keep the SMTP fixture port absent for this run. The C# fixture supplies model responses and does not require an API key.

```powershell
dotnet build
$env:JOBSEEKER_VERIFY_SQL = 'Server=localhost;Integrated Security=True;TrustServerCertificate=True'
dotnet run --no-build -- --verify-email-agent
Remove-Item Env:JOBSEEKER_VERIFY_SQL
```

For transport tests, verification/verify_email_agent.py launches a loopback STARTTLS fixture with a temporary OpenSSL certificate. Run `python ..\verification\verify_email_agent.py` after building with Python and OpenSSL on PATH in an isolated environment. The script uses SSL_CERT_FILE. Certificate trust behavior is platform dependent. Do not disable validation to make a test pass.

The browser harness additionally imports pymssql and Playwright, requires a test SQL login with exact Server, User ID and Password connection keys, a Chromium executable and an isolated test machine. Inspect its connection parsing and browser launch options first. Typical setup is `python -m pip install pymssql playwright`, then `python -m playwright install chromium`. With the required test environment set run `python ..\verification\verify_browser.py`. Browser and Python harness compatibility on this workstation was not verified. Historical RESULTS.md is evidence for an earlier snapshot.

## Test plan

These are reproducible test designs. Only the build and C# fixture run described in chapter 1 are reported as executed. For fault injection use a disposable copy and fake planner or transport. Keep external mail blocked. Never route a test to a recruiter.

|Case and steps|Expected result|Inspect|
|---|---|---|
|Register a fictional user, then repeat email.|First redirects to profile. Duplicate registration fails.|Register.cshtml.cs, Program.cs|
|Log out. Try wrong password then correct password on an unlocked account.|Invalid login stays on form. Correct login opens dashboard.|Login.cshtml.cs|
|Save C#, SQL and 2 years. Reload. Try duplicate answer keys.|Valid facts persist. Duplicate keys rejected.|Workspace.cs, Rules.cs|
|Upload small PDF, renamed text file and oversized document.|Only valid supported content within limit is saved.|ResumeStorage.cs|
|Use another account's download URL while signed in.|No file or notice returned.|Program.cs, OwnedPage.cs|
|Save fixture sender. Reload and disconnect.|Summary has no password. Connection disappears.|SenderAccounts.cs|
|Send to local test inbox, repeat immediately.|First includes test disclaimer and file. Second throttled.|TestEmail.cs|
|Run fixture with matching title and skill, then unrelated title.|Match can reach drafting. Local mismatch stops before API.|EmailJobs.cs, EmailAgentChecks.cs|
|Toggle location with Kolkata saved and Mumbai advertised. Try empty preference.|Unchecked permits city difference. Checked blocks it. Empty enabled list fails save.|Preferences.razor, Workspace.cs, EmailJobs.cs|
|Return a draft missing Skills or containing a literal URL.|Render rejects output. No SMTP or retained claim.|GeminiDraftPlanner.cs, EmailJobs.cs|
|Enable preview on one eligible synthetic row.|Simulated Submitted, reservation and local outcome, no HR acceptance.|Automation.cs, ApplicationEmailWorker.cs|
|Use a loopback SMTP fixture with a valid real-mode synthetic fixture job.|Exactly one application with attachment and a separate owner notice without one.|EmailApplicationProvider.cs, EmailAgentChecks.cs|
|Insert identical copies, then change wording but keep role, company and mailbox.|At most one retained role attempt per user and mode.|AutomationStore.cs, JobDbContext.cs|
|Set limit one and supply two matches. Try zero and eleven.|Only one retained daily reservation. Invalid limits rejected.|Workspace.cs, Rules.cs, AutomationStore.cs|
|Insert a list of addresses and rows aged 21 and 22 days.|Address list ignored. Day 21 in range, day 22 outside.|EmailJobs.cs|
|Point isolated host at unavailable test SQL instance. Restore connection.|Data calls fail. Worker logs cycle errors and retries. Check recovery before resuming.|AutoApplyWorker.cs|
|Return 429, malformed JSON or missing candidate from fake HTTP handler.|No send. Temporary AI failure can be reconsidered after cooldown.|GeminiDraftPlanner.cs, Automation.cs|
|Fixture rejects recipient, then separately simulates timeout.|Failed for explicit rejection, NeedsAttention for uncertain delivery. No blind resend.|EmailApplicationProvider.cs|
|Restart with synthetic Submitting and notification Sending records.|Interrupted records marked for review. Verify no second handoff.|AutomationStore.cs, ApplicationEmailWorker.cs|
|Change sender or pause after preparation before claim.|Stale work cannot pass the claim. Verify no outgoing message.|AutomationStore.cs|
|Compare history with two accounts and more than ten records.|Owner isolation, distinct pages, filtered counts, last page clamped.|WorkspaceStore.cs, EmailJobStore.cs|

# 19. Troubleshooting and debugging

|Problem|Possible Reason|How to Fix|
|---|---|---|
|Cannot load project or .slnx|Old SDK or IDE.|Check SDKs and runtimes, install .NET 10 tooling, open the csproj directly to isolate solution support.|
|dotnet ef missing|Wrong current directory or tools not restored.|Enter JobSeekerAutoSource, run dotnet tool restore and check dotnet ef --version.|
|NuGet restore fails|Feed unavailable or incorrect credentials.|Check dotnet nuget list source, authorized feed access and network trust.|
|Login to SQL fails|Different process identity, wrong instance or certificate.|Compare dbcontext info with intended target, verify service, login mapping and trusted certificate.|
|Invalid column UseLocation|Old schema or wrong database.|Compare all three migration IDs. Back up and apply reviewed migrations.|
|Cannot enable automation|Missing saved preferences, résumé or profile.|Save profile and file. Verify App_Data read access and save preferences.|
|Sign-in fails or repeats|Lockout, lost keys, cookie or wrong site scheme.|Check Identity result in debugger, key persistence, HTTPS and time. Avoid repeated login attempts.|
|Connecting message persists|Blazor script, circuit or proxy issue.|Check browser network requests, static assets, WebSockets and server logs.|
|No Matches rows|No reservation, stale catalog, disabled worker or changed match key.|Review dashboard reasons and live post. Verify date window, owner, mode and current skills.|
|Location seems ignored|Box unchecked or stale settings.|Save the flag, reload the form and inspect extracted location. Remote country does not filter.|
|AI unavailable|Missing secret, model access, quota, malformed response or prompt.|Check configuration source and prompt sections. Inspect sanitized HTTP status and five-minute cooldown.|
|SMTP authentication fails|Wrong profile or revoked app password.|Verify host, STARTTLS port, account policy and reconnect. First reconcile any uncertain attempt.|
|Test blocked|Throttle or no résumé.|Wait for throttle window and confirm a complete test profile.|
|No HR sends despite enabled status|Only preview enabled, cap used or spacing active.|Inspect flags and next eligibility. Verify consent before changing settings.|
|Notice failed after HR success|Changed sender version or separate transport failure.|Compare EmailStatus with Status. Inspect the owner preview. Do not resubmit the application.|
|Worker timestamp stops|Process stopped, pool idled or long cycle.|Check host lifetime, elapsed calls and service logs, then confirm a fresh cycle.|
|IIS startup failure|Hosting Bundle, permissions or missing content.|Check Event Viewer, app pool identity, correct publish directory, prompt.txt and writable private folder.|
|Previously saved mailbox cannot reconnect|Key ring lost or DPAPI context changed.|Restore matching protected keys safely or reauthorize the mailbox.|

## Debug one job without leaking data

1. Start with preview and a unique synthetic catalog ID. Check the build, environment, catalog day and flags. Compare the worker's last start with the row's posted date.
2. Set breakpoints in AutomationCycle.ProcessUserAsync, AutomationStore.JobsAsync and EmailJobRules.Reject. Inspect IDs, mode, boolean checks and SkipReason. Never copy passwords, request headers, prepared bodies or résumés into logs.
3. Step through GeminiRules.Evaluate and Render using the fixture. Check match metadata, location and required tokens. Then examine ClaimAsync, StillEnabledAsync and CompleteAsync. Avoid leaving a serializable transaction paused on a shared database.
4. Inspect ApplicationEmailWorker.DispatchAsync independently. The worker log for the job outcome concerns Status. The notice's EmailStatus is a separate result. For a missing history item compare the HistoryAsync evidence filter with DashboardAsync.
5. Reproduce a fix using the smallest failing fixture, run the full isolated checks and review schema drift. Retain only sanitized IDs, timestamps, modes and outcome categories in the incident report.

# 20. Limitations and roadmap

All proposals below are **Recommended Improvement**. They describe work to plan, not installed features.

|Priority|Observed gap or risk|Action and acceptance check|
|---|---|---|
|High|Recovery can affect a second live worker.|Add expiring owner leases, a durable queue and idempotent claim transitions. Test two hosts and a crash.|
|High|Test mail can send private attachments to arbitrary recipients. Throttle resets on restart.|Verify authorized test addresses, require explicit confirmation and persist abuse controls.|
|High|One skill can pass while mandatory skills are missing. Location is unstructured text.|Offer strict skill coverage, location normalization and remote eligibility with explicit evidence. Verify false positives against labeled fixtures.|
|High|No full retention policy, deletion UI or malware scanning.|Define retention, scan uploads, verify email ownership and test owner deletion without leaving private files.|
|High|AI failures and queue delays can be hard to distinguish.|Add safe metrics for latency, quotas, skipped reasons and stale worker heartbeat. Alert on threshold breaches.|
|Medium|Each user refresh reads catalog and prior jobs, then scans lists in a transaction. History groups all sent dates in memory.|Measure query plans. Batch by indexed dates, use lookup dictionaries and server-side aggregates. Compare load and lock duration before and after.|
|Medium|Search results require an attempt and can hide eligible jobs when slots are exhausted.|Separate evaluations from submissions. Provide a review queue without quota use.|
|Medium|No delivery or reply evidence.|Integrate provider delivery events and consented mailbox reply tracking. Distinguish accepted, bounced, replied and interviewed.|
|Medium|Operator SQL imports lack a management screen.|Add restricted admin dashboard, audited imports, duplicate review and job corrections.|
|Medium|No interview pipeline or application analytics.|Add owner-only interview stages and acceptance-to-reply reports.|
|Low|No automated follow-ups.|Add opt-in scheduling after reliable reply tracking, stop on reply or withdrawal and enforce caps.|
|Low|No subscriptions or plan management.|Introduce plans only after usage accounting, authorization and data isolation tests.|

# 21. Glossary

|Term|Meaning in this project|
|---|---|
|API|A defined way for programs to communicate. Gemini receives an HTTP request.|
|SMTP|Protocol for handing an email to a mail server.|
|STARTTLS|Upgrades the SMTP connection to encrypted TLS before credentials and content are sent.|
|ORM|Maps program objects to database rows so code can query objects.|
|Entity Framework Core|The .NET ORM used by JobDbContext.|
|Dependency injection|The host supplies services requested by a class, such as a planner.|
|Middleware|A stage in HTTP handling, such as authentication.|
|DTO|Data transfer object carrying selected values, such as DashboardData.|
|Repository|A data-access boundary. WorkspaceStore provides repository-like operations.|
|Background worker|A host-managed loop that runs without a browser request.|
|Authentication|Determines who signed in.|
|Authorization|Decides which resource that person may access.|
|Database migration|A named schema change, such as adding UseLocation.|
|Async / await|Allows code to wait for I/O without holding a thread for the full wait.|
|Cancellation token|A signal passed to work so it can stop during shutdown.|
|Rate limiting|Restricting work over time, such as five test attempts per hour.|
|AI prompt|Instructions controlling analysis or drafting in prompt.txt.|
|Logging|Recording diagnostic events such as a job ID and outcome.|
|Circuit|The server-side state for one interactive Blazor connection.|
|Reservation|A persisted attempt slot taken before a possible send.|
|Serializable transaction|SQL isolation used to coordinate competing claim checks and writes.|
|Primary / foreign key|A row identifier and a reference to another table's identifier.|
|UTC|Shared time standard for stored attempt timestamps. Local days are calculated separately.|
|Idempotent script|A script designed to skip migrations already recorded as applied.|
