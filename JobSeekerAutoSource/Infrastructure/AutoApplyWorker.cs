using JobSeekerAutoSource.Application;

namespace JobSeekerAutoSource.Infrastructure;

// Shared worker health is read by the dashboard without opening a database connection.
public sealed class WorkerState
{
    private long lastRunTicks; // Interlocked keeps the read/write thread-safe.
    private int completedRuns; // Count completed cycles for demo diagnostics.
    private long lastStartedTicks; // Track when the most recent scan began.
    private long nextRunTicks; // Track the next scheduled tick while idle.
    private int running; // A small atomic flag is safe across UI circuits.
    private int intervalSeconds = 30; // Default until the host reads configuration.
    public int IntervalSeconds => Volatile.Read(ref intervalSeconds); // Display the effective cadence.
    public bool IsRunning => Volatile.Read(ref running) == 1; // True only during a worker cycle.
    public DateTime? LastStartedUtc => ReadUtc(ref lastStartedTicks); // Show the last actual start.
    public DateTime? NextRunUtc => ReadUtc(ref nextRunTicks); // Show a scheduled idle tick.
    private static DateTime? ReadUtc(ref long ticks) => Interlocked.Read(ref ticks) is var value && value != 0 ? new DateTime(value, DateTimeKind.Utc) : null; // Convert atomic ticks to UTC.
    public void Configure(int seconds) => Volatile.Write(ref intervalSeconds, seconds); // Record the clamped configured interval.
    public void MarkStarted() { Interlocked.Exchange(ref lastStartedTicks, DateTime.UtcNow.Ticks); Interlocked.Exchange(ref nextRunTicks, 0); Volatile.Write(ref running, 1); } // Mark an active scan.
    public void MarkWaiting(DateTime nextUtc) { Interlocked.Exchange(ref nextRunTicks, nextUtc.Ticks); Volatile.Write(ref running, 0); } // Mark the next scheduled scan.
    public DateTime? LastRunUtc => Interlocked.Read(ref lastRunTicks) is var ticks && ticks != 0 ? new DateTime(ticks, DateTimeKind.Utc) : null; // Null before the first cycle.
    public int CompletedRuns => Volatile.Read(ref completedRuns); // Safe across circuits.
    public void MarkCompleted() { Interlocked.Exchange(ref lastRunTicks, DateTime.UtcNow.Ticks); Interlocked.Increment(ref completedRuns); } // Record the cycle completion.
}

// One host runs one sequential worker; each cycle creates a new scoped use case.
public sealed class AutoApplyWorker(IServiceScopeFactory scopes, IConfiguration configuration, WorkerState state, ILogger<AutoApplyWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = Math.Clamp(configuration.GetValue("Automation:IntervalSeconds", 30), 2, 3600); // User-configurable interval with safe bounds.
        state.Configure(seconds); // Expose the effective interval to the dashboard.
        var interval = TimeSpan.FromSeconds(seconds); // Retain one timer cadence for the host.
        var nextTick = DateTime.UtcNow.Add(interval); // The periodic timer's first scheduled tick.
        using var timer = new PeriodicTimer(interval); // Avoid overlapping callbacks.
        var recovered = false; // Recover once per host startup, including after a transient database failure.
        do
        {
            state.MarkStarted(); // Queue analysis and application processing are active.
            try
            {
                await using var scope = scopes.CreateAsyncScope(); // Create fresh services every run.
                var cycle = scope.ServiceProvider.GetRequiredService<AutomationCycle>(); // Resolve the application use case.
                if (!recovered) { await cycle.RecoverInterruptedAsync(stoppingToken); recovered = true; } // Quarantine interrupted attempts before processing.
                await cycle.RunAsync(stoppingToken); // Analyze and process opted-in candidates’ queued jobs.
                state.MarkCompleted(); // Expose last successful cycle to signed-in users.
                logger.LogInformation("Worker completed cycle {Cycle}", state.CompletedRuns);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; } // Normal host shutdown.
            catch (Exception ex) { logger.LogError("Worker cycle failed ({ErrorType}); will retry next interval", ex.GetType().Name); } // A temporary database or provider problem must not kill the host.
            state.MarkWaiting(nextTick > DateTime.UtcNow ? nextTick : DateTime.UtcNow); // A queued tick can run immediately after a long scan.
            if (!await timer.WaitForNextTickAsync(stoppingToken)) break; // Wait for the host's next scheduled cycle.
            do { nextTick = nextTick.Add(interval); } while (nextTick <= DateTime.UtcNow); // Coalesce missed ticks rather than overlap work.
        }
        while (!stoppingToken.IsCancellationRequested); // Keep ticking even with no browsers open.
    }
}
