using Microsoft.AspNetCore.DataProtection; // Persist the local credential-protection key ring.
using JobSeekerAutoSource.Application;
using JobSeekerAutoSource.Components;
using JobSeekerAutoSource.Infrastructure;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

// Test mode uses a fake model and, optionally, a disposable localhost STARTTLS receiver.
if (args.Contains("--verify-email-agent", StringComparer.Ordinal))
{
    var portArg = args.FirstOrDefault(a => a.StartsWith("--smtp-fixture-port=", StringComparison.Ordinal)); // Optional local test port only.
    int? port = portArg is null ? null : int.Parse(portArg.Split('=')[1]); // No remote SMTP destination can be supplied.
    await JobSeekerAutoSource.Infrastructure.Verification.EmailAgentChecks.RunAsync(port); // Offline contracts and local fixture only.
    return; // Never start the application host in test mode.
}

var builder = WebApplication.CreateBuilder(args); // Load appsettings, environment variables and development user secrets.
builder.Services.AddRazorComponents().AddInteractiveServerComponents(); // Enable Blazor Web App server interactivity.
builder.Services.AddRazorPages(); // Static account forms can safely set authentication cookies.
builder.Services.AddCascadingAuthenticationState(); // Make the signed-in principal available to Blazor.
builder.Services.AddScoped<AuthenticationStateProvider, RevalidatingIdentityState>(); // Revalidate long-lived authenticated circuits.

var connection = builder.Configuration.GetConnectionString("DefaultConnection") ?? string.Empty;
var databaseConfigured = !string.IsNullOrWhiteSpace(connection);
if (builder.Environment.IsDevelopment() && databaseConfigured)
    connection = SqlServerConnection.ForDevelopment(connection);
builder.Services.AddDbContextFactory<JobDbContext>(options => options.UseSqlServer(connection)); // SQL Server, no silently created SQLite database.
builder.Services.AddIdentity<IdentityUser, IdentityRole>(options => // Register Identity users and roles with explicit security options.
{
    options.User.RequireUniqueEmail = true; // One account per email.
    options.SignIn.RequireConfirmedAccount = false; // Local demo needs no external email service.
    options.Password.RequiredLength = 10; // Require a stronger local password.
    options.Lockout.MaxFailedAccessAttempts = 5; // Slow repeated sign-in attempts.
}).AddEntityFrameworkStores<JobDbContext>().AddDefaultTokenProviders(); // Persist Identity with EF Core.
builder.Services.ConfigureApplicationCookie(options => // Configure the authentication cookie and redirects.
{
    options.LoginPath = "/Account/Login"; // Redirect unauthorized HTTP requests to login.
    options.AccessDeniedPath = "/Account/Denied"; // Use the friendly denied page.
    options.Cookie.HttpOnly = true; // JavaScript cannot read the authentication cookie.
    options.Cookie.SameSite = SameSiteMode.Lax; // Restrict cross-site cookie sends.
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // Allow localhost HTTP; use HTTPS in deployments.
});
builder.Services.AddAuthorization(); // Enable page and endpoint authorization.
builder.Services.AddSingleton<IResumeStorage, ResumeStorage>(); // Private storage is shared across requests.
builder.Services.AddScoped<IWorkspaceStore, WorkspaceStore>(); // EF-backed owner-scoped data operations.
builder.Services.AddScoped<CandidateWorkspace>(); // Application-layer candidate use cases.
builder.Services.AddScoped<IAutomationStore, AutomationStore>(); // Transactional workflow persistence.
builder.Services.AddScoped<AutomationCycle>(); // New orchestration scope per cycle.
builder.Services.AddSingleton<WorkerState>(); // Share latest worker run with the dashboard.
var mailOptions = builder.Configuration.GetSection("Mail").Get<ApplicationMailOptions>() ?? new(); // Load mail credentials from user secrets/environment, not source.
builder.Services.AddSingleton(mailOptions); // Share immutable local mail settings.
if (databaseConfigured && builder.Configuration.GetValue("Automation:WorkersEnabled", true))
{
    builder.Services.AddHostedService<ApplicationEmailWorker>();
    builder.Services.AddHostedService<AutoApplyWorker>();
}
builder.Services.AddScoped<IEmailJobStore, EmailJobStore>(); // Owner-scoped private job queue.
builder.Services.AddScoped<EmailJobWorkspace>(); // Application input and duplicate validation.
// MonsterASP keeps site-private files beside the published application, across deployments.
var root = builder.Environment.ContentRootPath;
var privateFolder = Path.GetFullPath(Path.Combine(root, "..", "private"));
var usePrivateFolder = !builder.Environment.IsDevelopment() && Directory.Exists(privateFolder);
var keyFolder = Path.Combine(usePrivateFolder ? privateFolder : Path.Combine(root, "App_Data"), "keys");
Directory.CreateDirectory(keyFolder); // Create the persistent key ring folder.
if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(keyFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); // Restrict the local Unix key directory to this host account.
var dataProtection = builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keyFolder)).SetApplicationName("JobSeekerAutoSource"); // Survive restarts and local upgrades.
// A Windows IIS worker may lack a user profile. Never infer DPAPI support from the folder layout.
var useDpapi = builder.Configuration.GetValue("DataProtection:UseDpapi", builder.Environment.IsDevelopment());
if (OperatingSystem.IsWindows() && useDpapi) dataProtection.ProtectKeysWithDpapi();
var smtpProfiles = builder.Configuration.GetSection("EmailDelivery:Profiles").Get<SmtpProfile[]>() ?? []; // Host-approved SMTP endpoints only.
if (smtpProfiles.Any(p => string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Host) || string.IsNullOrWhiteSpace(p.Label) || p.Port is < 1 or > 65535) || smtpProfiles.Select(p => p.Id).Distinct().Count() != smtpProfiles.Length)
    throw new InvalidOperationException("Configure unique valid SMTP profiles."); // Reject unsafe or ambiguous operator configuration.
builder.Services.AddSingleton<IReadOnlyList<SmtpProfile>>(smtpProfiles); // Share immutable server configuration.
builder.Services.AddSingleton<ISenderAccounts, SenderAccounts>(); // Per-user encrypted settings; contexts are created per operation.
builder.Services.AddSingleton<SmtpEmailTransport>(); // Shared stateless SMTP helper.
builder.Services.AddSingleton<ISmtpEmailTransport>(services => services.GetRequiredService<SmtpEmailTransport>()); // Manual tests use the same SMTP transport.
builder.Services.AddSingleton<TestEmailThrottle>(); // Limit manual tests across circuits without touching job quotas.
builder.Services.AddScoped<TestEmailService>(); // Owner-scoped manual email use case.
builder.Services.AddSingleton(builder.Configuration.GetSection("Gemini").Get<GeminiOptions>() ?? new()); // Only server-side settings; API key comes from secrets.
builder.Services.AddSingleton(new GeminiPrompt(Path.Combine(builder.Environment.ContentRootPath, "prompt.txt"))); // Load editable prompts once at startup.
builder.Services.AddSingleton(new ScrapedPostWindow(builder.Configuration.GetValue<string>("Automation:CatalogTimeZoneId") ?? "Asia/Kolkata")); // Operator's local posted-date window. // API key from user secrets or environment.
builder.Services.AddHttpClient<IEmailDraftPlanner, GeminiDraftPlanner>(client => client.Timeout = TimeSpan.FromSeconds(45))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }); // Never redirect API credentials.
builder.Services.AddScoped<IApplicationProvider, EmailApplicationProvider>(); // The only active submission provider; legacy boards are not contacted.
var app = builder.Build(); // Construct the host from registered services.
app.Logger.LogInformation("Data Protection storage: {Store}, Windows DPAPI enabled: {UseDpapi}",
    usePrivateFolder ? "private/keys" : "App_Data/keys", OperatingSystem.IsWindows() && useDpapi);
if (!databaseConfigured)
{
    app.Logger.LogError("Database configuration is missing. Set ConnectionStrings__DefaultConnection and restart the site. Account forms and workers are disabled.");
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/Account/Login") || context.Request.Path.StartsWithSegments("/Account/Register"))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsync("Account services are unavailable. Please contact the site administrator.");
            return;
        }
        await next(context);
    });
}
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/error", createScopeForErrors: true); // Avoid exposing production exception details.
app.UseStaticFiles(); // Serve CSS and Blazor static assets; App_Data is outside wwwroot.
app.MapStaticAssets(); // Map fingerprinted framework/static web assets including blazor.web.js.
app.UseAuthentication(); // Resolve authentication cookies.
app.UseAuthorization(); // Enforce protected pages and endpoints.
app.UseAntiforgery(); // Protect authenticated form posts.
app.MapRazorPages(); // Register static account pages.
app.MapRazorComponents<App>().AddInteractiveServerRenderMode(); // Register interactive application pages.
app.MapGet("/resume/{ownerId}", async (string ownerId, ClaimsPrincipal user, CandidateWorkspace workspace, IResumeStorage storage, HttpContext context) => // Expose only an authenticated, ownership-checked download route.
{
    var actual = user.FindFirstValue(ClaimTypes.NameIdentifier); // Derive owner from the authenticated cookie, never from form data.
    if (actual is null || actual != ownerId) return Results.NotFound(); // Never expose another account's file.
    var profile = await workspace.ProfileAsync(actual, context.RequestAborted); // Owner-scoped lookup.
    var path = storage.Resolve(profile?.ResumeFile); // Resolve generated private storage path.
    if (path is null) return Results.NotFound(); // Missing file has no public URL.
    context.Response.Headers.CacheControl = "no-store"; // Do not cache sensitive downloads.
    context.Response.Headers.XContentTypeOptions = "nosniff"; // Prevent content type sniffing.
    var ext = Path.GetExtension(path); // Use validated extension.
    var mime = ext == ".pdf" ? "application/pdf" : "application/vnd.openxmlformats-officedocument.wordprocessingml.document"; // Serve the correct format.
    return Results.File(path, mime, "resume" + ext); // Force a download rather than rendering uploaded content.
}).RequireAuthorization(); // Anonymous requests cannot reach the file.
// Show the exact owner-only notification, including safe local previews, without sending or resending anything.
app.MapGet("/application-email/{id:int}", async (int id, ClaimsPrincipal user, IDbContextFactory<JobDbContext> factory, HttpContext context) =>
{
    var owner = user.FindFirstValue(ClaimTypes.NameIdentifier); // Never trust a user ID from a URL.
    if (owner is null) return Results.NotFound(); // An authenticated account is required.
    await using var db = await factory.CreateDbContextAsync(context.RequestAborted); // Short-lived owner lookup.
    var record = await db.Applications.AsNoTracking().Include(a => a.Job).SingleOrDefaultAsync(a => a.Id == id && a.UserId == owner, context.RequestAborted); // Only this account's attempt.
    if (record is null || record.EmailStatus is JobSeekerAutoSource.Domain.ApplicationEmailStatus.NotQueued or JobSeekerAutoSource.Domain.ApplicationEmailStatus.AwaitingOutcome) return Results.NotFound(); // No completed notification exists.
    var email = ApplicationEmail.Compose(record); // Use the same exact body as the dispatcher.
    context.Response.Headers.CacheControl = "no-store"; // Do not cache private application details.
    context.Response.Headers.XContentTypeOptions = "nosniff"; // Force interpretation as plain text.
    return Results.Text($"To: {record.EmailRecipient}\nSubject: {email.Subject}\nMail status: {record.EmailStatus}\n{record.EmailDeliveryNote}\n\n{email.Body}", "text/plain; charset=utf-8"); // Plain text is safe even with user-entered values.
}).RequireAuthorization(); // Prevent anonymous access.
app.Run(); // Start the web host and periodic background automation.
