# JobSeeker Auto — SQL Server + Gemini (V7)

A single .NET 10 ASP.NET Core Blazor Web App (Interactive Server) with Identity, EF Core, SQL Server, an automatic background worker and Gemini-powered email applications. Developed and maintained by Biplab.

## What happens automatically

1. An operator manually inserts real vacancies in dbo.JobsScrapData. Candidates never enter recruiter details.
2. Each candidate creates an account, fills their profile and uploads a PDF/DOCX résumé, connects their own sending mailbox and saves matching preferences.
3. The worker reads valid posts from today through 21 days ago, inclusive, excluding future posts. The catalog's default time zone is Asia/Kolkata.
4. A local check requires a saved target title and at least one saved skill in the post, ignoring case and matching whole terms. One matching skill passes the skills check even when other required skills are missing. Gemini extracts the exact company, title, location and any apply link from the post, assesses the candidate's saved preferences and requirements, and produces a structured match assessment. Local business rules also validate that assessment. Incomplete or uncertain eligibility is skipped, with the reason recorded.
5. Only a verified match triggers a second Gemini call to write a tailored subject and body. The server inserts the real candidate's approved facts, name, email and phone, and attaches the saved résumé. The original mail column, not Gemini output, determines the recipient.
6. The worker rechecks consent, candidate/profile changes, live source, résumé, date range, quota and duplicate keys, reserves an attempt transactionally, and then sends outside the transaction. Unknown delivery outcomes require reconciliation, not automatic resend.
7. The first eligible HR email can send immediately. Further HR attempts wait at least 24 hours divided by the saved daily limit (2 hours 24 minutes for 10). The worker uses the saved SMTP acceptance time, or the reservation time for an unsuccessful or uncertain attempt. Midnight resets the count without shortening the wait. Previews count toward the daily cap but do not start the HR interval.
8. The dashboard and Application History track company, role, recipient, outcome, mail content, daily sends and skips. Real SMTP acceptance triggers a separate outcome notification to the connected mailbox; it does not establish HR receipt or interview success. Preview mode sends nothing.

Only insert genuine recruitment posts explicitly inviting email applications; do not use for unsolicited mass mail. Keep data and accounts private. Only the host must stay running; the browser and user session can close.

## Windows prerequisites and SQL Server

- .NET 10 SDK, SQL Server (running default localhost instance), Windows Authentication permitted to create a new database.
- Optional: Visual Studio, Rider or SQL Server Management Studio.
- Google Gemini API key and authorized mailbox for real sends. New candidate accounts default to preview-only consent but still require a configured Gemini key for actual analysis and drafting.

Extract the archive. In PowerShell, navigate into the **inner** JobSeekerAutoSource folder containing JobSeekerAutoSource.csproj, appsettings.json and dotnet-tools.json.

```powershell
dotnet --version
dotnet restore
Unblock-File -Path ".\dotnet-tools.json"
dotnet tool restore
dotnet ef database update
dotnet user-secrets set "Gemini:ApiKey" "YOUR_GEMINI_API_KEY"
dotnet build
dotnet run --launch-profile http
```

Open the URL printed by dotnet run. If Windows marks other archive files blocked, unblock the ZIP before extracting or use Get-ChildItem -Recurse -File | Unblock-File in the extracted folder. Run these commands from the project folder rather than the outer solution folder. If the EF tool is not recognized, verify that dotnet-tools.json is in the current folder and restore the tool.

The connection is in appsettings.json:

```text
Server=localhost;Database=JobSeekerAuto;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True;Connect Timeout=15
```

This local-only default uses Windows Authentication and trusts the development server certificate. For a named SQL Server instance, edit DefaultConnection, e.g. Server=localhost\SQLEXPRESS (in JSON, use a double backslash). Production must use trusted certificates, least-privilege database credentials and a secure secret store. Override via ConnectionStrings__DefaultConnection or user secrets, never commit passwords.

The migration creates JobSeekerAuto and all Identity/application tables on SQL Server. It does not transfer older SQLite data or automatically import old accounts/résumés; keep backups of previous data and use a separately reviewed migration if needed. No SQLite provider or EnsureCreated remains. For deployment through a database administrator, database/InitialSqlServer.sql is an idempotent EF migration script (first select/create the intended empty database, then execute).

## JobsScrapData

| SQL column | Type | Purpose |
| --- | --- | --- |
| id | int identity, primary key | Unique source record |
| posted_date | date | Date vacancy was published |
| text | nvarchar(max) | Complete original job post |
| mail | nvarchar(255) | One verified recruitment email address |

Use SSMS to insert rows manually. See database/JobsScrapData.sql for a query and synthetic preview example. A usable post should specify employer, title, full job requirements, minimum experience, skills, arrangement, employment type, experience level, location (remote countries if applicable), and invite email applications. Include a public vacancy URL where available. If required information is unclear, no email is sent. Blank/invalid or multiple recipients are rejected. Do not store mailbox passwords or sensitive private information in this table.

An index on posted_date supports the window query. Editing or removing a row changes eligibility for future attempts; already submitted/uncertain applications remain in the history. Unique per-user source/job and normalized recipient+role indexes defend against repeated sends. A preview and real send are distinct modes.

## New in V7: Test your sending mailbox

1. Register/sign in and save the Profile (name, contact email, mobile, experience, skills and PDF/DOCX resume).
2. In **Email settings**, enter your sending address and valid SMTP app password, then click **Save sending account**.
3. In the new **Send test email** section, enter a destination mailbox you control or have permission to use (for example, your alternate email address). Click **Send test email**.
4. The app sends a real plain-text email from your saved SMTP account with the subject prefixed [TEST]. It contains the signed-in candidate's saved name, contact email, phone, skills and years of experience, plus the uploaded resume attachment. It uses the first saved target job title if available; otherwise it says "a suitable position". It does not invent an employer or qualifications.
5. Check the result and open the recipient's inbox or spam folder. SMTP acceptance means the mail server accepted the message; it is not a guarantee of inbox delivery. If not confirmed, review the sender address, app password, service and Sent mail before retrying.

This is an explicit manual test, not an automatic job application. It works without a Gemini API key, job data or enabling automatic submissions. It creates no application history, no recruiter record, no candidate outcome notification and uses no daily application slots. A separate process-local limit permits up to five SMTP test attempts per hour per user with at least 30 seconds between attempts; it resets when the host restarts. Always test with your own address or a consenting recipient, as your real contact details and resume are attached.

The new feature requires no database change; V6 databases are compatible.

## Configure Gemini

1. Obtain a key at https://aistudio.google.com/apikey using an account you control.
2. Run dotnet user-secrets set "Gemini:ApiKey" "YOUR_GEMINI_API_KEY" from the inner project.
3. The configured model is gemini-3.1-flash-lite. Override Gemini:Model if your account or region needs another structured-output-capable Gemini model.
4. Restart the host. Missing key or API errors never produce a successful send.
5. Edit **JobSeekerAutoSource/prompt.txt** to customize analysis ([ANALYZE]) and wording ([DRAFT]). Keep both sections and required placeholders; restart after editing. The model output is validated against structured contracts.

Official references: https://ai.google.dev/gemini-api/docs/structured-output and https://ai.google.dev/gemini-api/docs/api-key . The app calls the official generateContent endpoint via HttpClient, with the key in a header. Job text (with email addresses redacted), matching saved skills, experience and matching preferences are sent to Gemini. The candidate's name, contact information, résumé and SMTP secret are not explicitly sent to Gemini; do not include private data in job text. Review the external provider's data policies before enabling automation.

## Candidate setup and sending

- Register a new user; there is no shared production demo password.
- Profile: name, contact email, phone, skills, experience, PDF/DOCX résumé. Review the exact values.
- Email settings: choose the supported Gmail SMTP profile, enter your own Gmail address and app password. Use an authorized account with app passwords enabled, not the ordinary account password. Stored sending passwords are protected with ASP.NET Core Data Protection.
- Job preferences: e.g. .NET Developer, Kolkata, OnSite, FullTime, Junior. Choose the daily attempt limit (1–10), your time zone, and check Enable automatic submissions. Check Use location for job search and emails to require one of your comma-separated preferred locations in the advertised location. Unchecked by default, this keeps your saved locations and ignores them. Remote country is ignored. The work arrangement still applies.
- Preview first: leave Allow real HR emails unchecked. Insert the synthetic row; with Gemini configured it can produce a visible draft for a matching profile. Preview emails are never sent.
- To send real applications, configure an authorized sending mailbox, then explicitly enable Allow real HR emails. Only real verified recruitment addresses in your operator-maintained table should be present. Check Dashboard, Tracked jobs and Application history. A history row marked Submitted in real mode means SMTP accepted it. NeedsAttention is ambiguous; investigate instead of resending.
- Dashboard Pause/Resume controls the worker. Daily attempts are reserved according to the candidate's time zone; successful real sends and previews are counted separately.

## Configuration explained

- DefaultConnection: SQL Server location/database/authentication.
- Automation:IntervalSeconds: worker check interval (default 30 seconds).
- Automation:CatalogTimeZoneId: local date for source posts (default Asia/Kolkata).
- Gemini:Model and Gemini:ApiKey: model name and secret; API key is omitted from checked-in JSON.
- Mail:Mode: legacy fallback notification configuration (Preview or Smtp). Connected-mailbox job applications and their outcome notifications use the individual candidate’s saved SMTP account and explicit Allow real HR emails preference, not this fallback setting.
- EmailDelivery:Profiles: approved SMTP hosts, labels, ports. Gmail is the default; new authorized STARTTLS mailboxes can be configured by the operator.
- Logging: structured worker diagnostics without logging credentials or email body.

## Folder structure

- Domain: entities and core rules.
- Application: matching, application claims, workflow and provider contracts.
- Infrastructure: EF Core SQL Server migrations, data access, Gemini client, SMTP, résumé storage and workers.
- Components / Pages: interactive Blazor and Identity screens.
- prompt.txt: editable Gemini prompts.
- database: migration SQL and source-table examples.
- verification: synthetic model/database/SMTP tests and results.

## Deployment

Publish with dotnet publish -c Release. Configure real SQL Server access and API secrets via environment variables (Gemini__ApiKey, ConnectionStrings__DefaultConnection), preserve App_Data/ résumés and persistent Data Protection keys (protect the key directory with restrictive filesystem permissions and configure key encryption at rest for production), and do not expose that directory through the web server. Protect the app with HTTPS. Back up SQL Server and private storage. Apply migrations before starting. Keep the ASP.NET Core process running via Windows Service, IIS always-running with idle timeout disabled and hosted background work supported, or a service manager. Closing the browser is fine; stopping or recycling the host stops processing until it starts again. Use a single worker instance unless coordinating deployment carefully, and monitor SMTP limits, API quotas and NeedsAttention outcomes. No local database, key, credential, or résumé is included in this archive.

## Verification

See verification/RESULTS.md. The isolated SQL Server/SMTP verification uses a fake Gemini HTTP response fixture and local synthetic recipients. Browser tests exercise the new Send test email section against a local STARTTLS fixture. It does not call live Gemini or send real recruiter mail.


To reproduce offline verification after restoring/building, set JOBSEEKER_VERIFY_SQL to a disposable SQL Server test connection with permission to create and drop temporary databases (never use production). The tests use random verification database names. Install Python and the required fixtures (openssl for the local TLS test; playwright and pymssql for the browser test). Run python verification/verify_email_agent.py from the outer solution folder. For browser testing install Chromium with Playwright or set CHROME_PATH to a compatible Chromium executable and run python verification/verify_browser.py. These scripts never contact live Gemini or real HR addresses; the browser tests use the same local authenticated STARTTLS fixture and test-only synthetic profile and recipient. The SQL Server login used in verification must be a synthetic test login; the browser fixture expects Server, User ID and Password connection-string fields.
