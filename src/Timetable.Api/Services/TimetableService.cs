using Microsoft.Extensions.Options;
using Timetable.Api.Models;
using Timetable.Api.Persistence;
using Timetable.Core;
using Timetable.Core.Domain;
using Timetable.Core.Reporting;

namespace Timetable.Api.Services;

public sealed class TimetableApiOptions
{
    public const string Section = "Timetable";

    /// <summary>Dataset folder (relative paths resolve against the content root, then its parents).</summary>
    public string DataDirectory { get; set; } = "../../../data";

    public bool PersistenceEnabled { get; set; } = true;

    public int DefaultTimeLimitSeconds { get; set; } = 180;

    public int MaxTimeLimitSeconds { get; set; } = 600;
}

/// <summary>
/// Application service: owns the loaded dataset and the latest result, serialises solves (one at a time),
/// and persists runs when PostgreSQL is configured.
/// </summary>
public sealed class TimetableService(
    IOptions<TimetableApiOptions> options,
    IHostEnvironment env,
    IServiceScopeFactory scopes,
    PersistenceState persistence,
    ILogger<TimetableService> logger)
{
    private readonly SemaphoreSlim _solveLock = new(1, 1);
    private readonly object _gate = new();
    private SchoolDataset? _dataset;
    private DatasetReport? _lastReport;
    private TimetableResult? _lastResult;
    private DateTimeOffset? _solveStartedAt;

    public bool IsSolving => _solveStartedAt is not null;
    public DateTimeOffset? SolveStartedAt => _solveStartedAt;
    public DatasetReport? LastReport { get { lock (_gate) return _lastReport; } }
    public TimetableResult? LastResult { get { lock (_gate) return _lastResult; } }

    public string ResolveDataDirectory()
    {
        var configured = options.Value.DataDirectory;
        if (Path.IsPathRooted(configured)) return configured;

        // Try content root, then walk up (works for `dotnet run`, tests and Docker /app/data).
        var dir = new DirectoryInfo(env.ContentRootPath);
        var candidates = new List<string> { Path.GetFullPath(Path.Combine(env.ContentRootPath, configured)) };
        while (dir is not null) { candidates.Add(Path.Combine(dir.FullName, "data")); dir = dir.Parent; }
        return candidates.FirstOrDefault(c => File.Exists(Path.Combine(c, "sections.json"))) ?? candidates[0];
    }

    public async Task<DatasetReport> LoadDataAsync(GenerateRequest request, CancellationToken ct)
    {
        var dataset = TimetableEngine.LoadDataset(ResolveDataDirectory());
        var (_, report) = TimetableEngine.Prepare(dataset, request.ToOptions(options.Value));
        lock (_gate)
        {
            _dataset = dataset;
            _lastReport = report;
        }

        await WithRepository(r => r.SaveDatasetLoadAsync(report, ct), "save dataset load");
        return report;
    }

    /// <summary>Runs a full generation. Returns null when another solve is already in progress.</summary>
    public async Task<TimetableResult?> GenerateAsync(GenerateRequest request, CancellationToken ct)
    {
        if (!await _solveLock.WaitAsync(0, ct)) return null;
        try
        {
            _solveStartedAt = DateTimeOffset.UtcNow;
            var engineOptions = request.ToOptions(options.Value);

            SchoolDataset dataset;
            lock (_gate) dataset = _dataset ??= TimetableEngine.LoadDataset(ResolveDataDirectory());
            if (request.ReloadData) dataset = TimetableEngine.LoadDataset(ResolveDataDirectory());

            var (input, report) = TimetableEngine.Prepare(dataset, engineOptions);
            logger.LogInformation("Generating: {Reqs} requirements, {Periods} periods, limit {Limit}s", input.Requirements.Count, input.PeriodsSchedulable, engineOptions.TimeLimitSeconds);

            // The solve is CPU-bound; run it off the request thread. Client disconnects stop the search early.
            var result = await Task.Run(() => TimetableEngine.Generate(input, engineOptions, ct), CancellationToken.None);
            result.RunId = Guid.NewGuid().ToString();
            logger.LogInformation("Solver status {Status} in {Ms} ms, {Slots} slots", result.Solver.Status, result.Solver.WallTimeMs, result.Summary.TotalSlotsScheduled);

            lock (_gate)
            {
                _dataset = dataset;
                _lastReport = report;
                _lastResult = result;
            }

            await WithRepository(r => r.SaveRunAsync(result, CancellationToken.None), "save run");
            return result;
        }
        finally
        {
            _solveStartedAt = null;
            _solveLock.Release();
        }
    }

    public async Task<IReadOnlyList<RunListItem>> ListRunsAsync(int take, CancellationToken ct) =>
        await WithRepository(r => r.ListRunsAsync(take, ct), "list runs") ?? [];

    public async Task<TimetableResult?> GetRunAsync(Guid id, CancellationToken ct)
    {
        if (LastResult is { } last && last.RunId == id.ToString()) return last;
        return await WithRepository(r => r.GetRunAsync(id, ct), "get run");
    }

    /// <summary>On startup: restore the latest successful run so GET endpoints work after a restart.</summary>
    public async Task RestoreLatestAsync(CancellationToken ct)
    {
        var latest = await WithRepository(r => r.GetLatestSuccessfulAsync(ct), "restore latest run");
        if (latest is null) return;
        lock (_gate) _lastResult ??= latest;
        logger.LogInformation("Restored run {RunId} ({Status}) from PostgreSQL", latest.RunId, latest.Solver.Status);
    }

    private async Task WithRepository(Func<TimetableRepository, Task> action, string what) =>
        await WithRepository<object?>(async r => { await action(r); return null; }, what);

    private async Task<T?> WithRepository<T>(Func<TimetableRepository, Task<T>> action, string what)
    {
        if (!persistence.Available) return default;
        try
        {
            using var scope = scopes.CreateScope();
            return await action(scope.ServiceProvider.GetRequiredService<TimetableRepository>());
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "PostgreSQL unavailable ({What}); continuing in-memory", what);
            return default;
        }
    }
}

/// <summary>Set at startup after the database is (or is not) reachable.</summary>
public sealed class PersistenceState
{
    public bool Available { get; set; }
    public string? Reason { get; set; }
}
