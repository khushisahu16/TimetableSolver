using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Timetable.Core;
using Timetable.Core.Data;
using Timetable.Core.Reporting;

// ─────────────────────────────────────────────────────────────────────────────
//  Timetable CLI — console host for the same engine the Web API uses.
//
//  dotnet run --project src/Timetable.Cli -- generate --data ../data --out ../sample-output/full-run.json
//  dotnet run --project src/Timetable.Cli -- load     --data ../data --out ../sample-output/load-report.json
//  dotnet run --project src/Timetable.Cli -- export-xlsx --data ../data --out ../sample-output/derived-section-assignments.xlsx
// ─────────────────────────────────────────────────────────────────────────────

var jsonOptions = new JsonSerializerOptions
{
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    Converters = { new JsonStringEnumConverter() }
};

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    PrintHelp();
    return 0;
}

var command = args[0].ToLowerInvariant();
var opts = ParseArgs(args.Skip(1).ToArray());
var dataDir = opts.GetValueOrDefault("data") ?? FindDataDirectory();
var options = new TimetableOptions
{
    TimeLimitSeconds = int.Parse(opts.GetValueOrDefault("time") ?? "180"),
    Workers = int.Parse(opts.GetValueOrDefault("workers") ?? "8"),
    RandomSeed = int.Parse(opts.GetValueOrDefault("seed") ?? "42"),
    StrictBlocks = opts.ContainsKey("strict-blocks"),
    AliasOverridesPlaceholder = opts.ContainsKey("alias-over-placeholder"),
    ZeroWorkload = opts.GetValueOrDefault("zero-workload")?.ToLowerInvariant() == "exclude" ? ZeroWorkloadPolicy.Exclude : ZeroWorkloadPolicy.Reconcile,
    IncludePrePrimary = opts.ContainsKey("include-pre-primary"),
    SoftConstraints = !opts.ContainsKey("no-soft"),
    DiagnoseInfeasibility = !opts.ContainsKey("no-diagnose"),
    SectionFilter = opts.GetValueOrDefault("sections")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
};

try
{
    Console.Error.WriteLine($"Data directory: {Path.GetFullPath(dataDir)}");
    var dataset = TimetableEngine.LoadDataset(dataDir);

    switch (command)
    {
        case "load":
        {
            var (input, report) = TimetableEngine.Prepare(dataset, options);
            PrintLoadSummary(report);
            if (opts.TryGetValue("dump-requirements", out var dump) && dump is not null)
            {
                var rows = input.Requirements.Select(r => new
                {
                    r.Index, sectionId = r.Section.Id, section = r.Section.DisplayName, curriculumKey = r.Section.CurriculumKey,
                    subject = r.Item.Name, type = r.Item.Type.ToString(), periodsPerDay = r.Item.PeriodsPerDay, periodsPerWeek = r.Item.PeriodsPerWeek,
                    teacherCode = r.IsTeacherBooked ? r.Teacher!.Code : null, resolution = r.TeacherResolution
                });
                await WriteJson(dump, rows);
            }
            await WriteOutput(opts.GetValueOrDefault("out"), report);
            return report.PreSolveFindings.Any(f => f.Contains("BLOCKING")) ? 2 : 0;
        }

        case "generate":
        {
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); Console.Error.WriteLine("Stopping search — best solution so far will be returned…"); };

            var (input, report) = TimetableEngine.Prepare(dataset, options);
            PrintLoadSummary(report);
            Console.Error.WriteLine($"Solving {input.Requirements.Count} section-subject requirements ({input.PeriodsSchedulable} periods) with CP-SAT, limit {options.TimeLimitSeconds}s, {options.Workers} workers…");

            var result = TimetableEngine.Generate(input, options, cts.Token);
            result.RunId = $"cli-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
            PrintResultSummary(result);
            await WriteOutput(opts.GetValueOrDefault("out"), result);
            return result.Success ? 0 : 3;
        }

        case "export-xlsx":
        {
            var (input, _) = TimetableEngine.Prepare(dataset, options);
            var outPath = opts.GetValueOrDefault("out") ?? "derived-section-assignments.xlsx";
            var rows = input.Requirements.Where(r => r.IsTeacherBooked)
                .Select(r => (r.Section, new Timetable.Core.Domain.AssignmentRow(r.Teacher!.Code, r.Teacher.Name, r.Section.CurriculumKey, r.Section.Id, "Subject", r.Item.Name, r.Item.PeriodsPerWeek, r.TeacherResolution)))
                .Concat(input.Unschedulable.SelectMany(kv => kv.Value.Select(u =>
                {
                    var s = input.SchedulableSections.First(x => x.Id == kv.Key);
                    return (s, new Timetable.Core.Domain.AssignmentRow(Timetable.Core.Domain.Teacher.PlaceholderCode, "Unassigned Teacher", s.CurriculumKey, s.Id, "Subject", u.Item.Name, u.Item.PeriodsPerWeek, u.Reason));
                })));
            ExcelAssignmentLoader.Export(outPath, rows);
            Console.Error.WriteLine($"Wrote {Path.GetFullPath(outPath)} (sheet '{ExcelAssignmentLoader.PreferredSheet}'). Rename to {ExcelAssignmentLoader.FileName} and place it in a data folder to load section-level rows.");
            return 0;
        }

        default:
            Console.Error.WriteLine($"Unknown command '{command}'.");
            PrintHelp();
            return 1;
    }
}
catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException or ArgumentException)
{
    Console.Error.WriteLine($"ERROR: {ex.Message}");
    return 1;
}

async Task WriteOutput<T>(string? path, T value)
{
    if (path is null)
    {
        Console.WriteLine(JsonSerializer.Serialize(value, jsonOptions));
        return;
    }
    await WriteJson(path, value);
    Console.Error.WriteLine($"Wrote {Path.GetFullPath(path)}");
}

async Task WriteJson<T>(string path, T value)
{
    var dir = Path.GetDirectoryName(Path.GetFullPath(path));
    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    await File.WriteAllTextAsync(path, JsonSerializer.Serialize(value, jsonOptions));
}

static void PrintLoadSummary(DatasetReport r)
{
    Console.Error.WriteLine($"""
        ── Dataset ─────────────────────────────────────────────
         Assignment source     : {r.AssignmentSource}
         Sections              : {r.SectionsTotal} total, {r.SectionsSchedulable} schedulable
         Assignment rows       : {r.AssignmentRows} ({r.PlaceholderRows} UNASSIGNED-TT, {r.ZeroWorkloadRows} zero-workload)
         Teachers              : {r.TeachersWithAssignments} with assignments, {r.TeachersWithoutAssignments} without
         Requirements          : {r.LessonRequirements} section-subjects, {r.PeriodsSchedulable}/{r.PeriodsDemanded} periods schedulable
         Data conflicts        : {r.DataConflicts.Count(c => c.Severity == ConflictSeverity.Error)} errors, {r.DataConflicts.Count(c => c.Severity == ConflictSeverity.Warning)} warnings, {r.DataConflicts.Count(c => c.Severity == ConflictSeverity.Info)} info
        """);
    foreach (var f in r.PreSolveFindings) Console.Error.WriteLine($"  pre-solve: {f}");
}

static void PrintResultSummary(TimetableResult r)
{
    var failed = string.Join(", ", r.Validation.HardRuleChecks.Where(c => !c.Passed).Select(c => c.RuleId));
    var checks = failed.Length > 0 ? "FAILED: " + failed : "all checks passed";
    Console.Error.WriteLine($"""
        ── Result ──────────────────────────────────────────────
         Status                : {r.Solver.Status} in {r.Solver.WallTimeMs} ms (limit {r.Solver.TimeLimitSeconds}s), objective {r.Solver.ObjectiveValue?.ToString() ?? "-"} (bound {r.Solver.BestObjectiveBound?.ToString() ?? "-"})
         Model                 : {r.Solver.Variables} variables, {r.Solver.Constraints} constraints
         Sections              : {r.Summary.SectionsScheduled} scheduled ({r.Summary.SectionsFullyScheduled} fully), {r.Summary.SectionsExcluded} excluded
         Slots                 : {r.Summary.TotalSlotsScheduled} scheduled / {r.Summary.TotalSlotsSchedulable} schedulable / {r.Summary.TotalSlotsCapacity} capacity
         Teachers              : {r.Summary.TeachersInvolved}
         Hard rules satisfied  : {r.Validation.HardConstraintsSatisfied} ({checks})
         Soft penalty          : {r.Validation.SoftConstraintPenalty}
        """);
    foreach (var c in r.SchedulingConflicts) Console.Error.WriteLine($"  scheduling: {c}");
}

static Dictionary<string, string?> ParseArgs(string[] a)
{
    var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < a.Length; i++)
    {
        if (!a[i].StartsWith("--")) continue;
        var key = a[i][2..];
        var value = i + 1 < a.Length && !a[i + 1].StartsWith("--") ? a[++i] : null;
        d[key] = value;
    }
    return d;
}

static string FindDataDirectory()
{
    // Walk up from the working directory looking for data/sections.json (repo root layout).
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (dir is not null)
    {
        var candidate = Path.Combine(dir.FullName, "data");
        if (File.Exists(Path.Combine(candidate, DatasetLoader.SectionsFile))) return candidate;
        dir = dir.Parent;
    }
    return "data";
}

static void PrintHelp() => Console.Error.WriteLine("""
    Usage: timetable <command> [options]

    Commands:
      load          Load + validate the dataset, print data conflicts and pre-solve findings (JSON)
      generate      Build the CP-SAT model, solve, write the full result JSON
      export-xlsx   Write the derived section-level assignments in TEACHER_CLASS_ALLOCATION.xlsx layout

    Options:
      --data <dir>               Dataset folder (default: nearest ./data with sections.json)
      --out <file>               Output file (default: stdout)
      --time <seconds>           Solver time limit (default 180)
      --workers <n>              CP-SAT workers (default 8)
      --seed <n>                 Random seed (default 42)
      --strict-blocks            Never split block subjects beyond the odd period (may be INFEASIBLE)
      --alias-over-placeholder   Let generic 'English' teachers override UNASSIGNED-TT rows (INFEASIBLE demo)
      --zero-workload exclude    Drop zero-workload rows instead of reconciling them
      --include-pre-primary      Try to schedule Pre-Primary sections (no curriculum → reported)
      --no-soft                  Disable the soft objective
      --no-diagnose              Skip infeasibility diagnosis solves
      --sections a,b,c           Only these section ids
      --dump-requirements <file> (load) write resolved section-subject requirements
    """);
