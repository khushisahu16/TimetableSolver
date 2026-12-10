using Timetable.Core.Constraints;
using Timetable.Core.Data;
using Timetable.Core.Domain;
using Timetable.Core.Reporting;
using Timetable.Core.Solver;

namespace Timetable.Core;

/// <summary>
/// Facade used by the API and CLI:  Data → Constraints → Solver → Reporting.
/// </summary>
public static class TimetableEngine
{
    public static SchoolDataset LoadDataset(string dataDirectory) => DatasetLoader.Load(dataDirectory);

    public static (ResolvedInput Input, DatasetReport Report) Prepare(SchoolDataset dataset, TimetableOptions options)
    {
        options.Validate();
        var input = AssignmentResolver.Resolve(dataset, options);
        var findings = PreSolveAnalyzer.Analyze(input, options);

        var report = new DatasetReport
        {
            DataDirectory = dataset.DataDirectory,
            AssignmentSource = dataset.AssignmentSource,
            SectionsTotal = dataset.Sections.Count,
            SectionsSchedulable = input.SchedulableSections.Count,
            CurriculumClasses = dataset.Curriculum.Count,
            AssignmentRows = dataset.Assignments.Count,
            PlaceholderRows = input.PlaceholderRows,
            ZeroWorkloadRows = input.ZeroWorkloadRows,
            TeachersWithAssignments = dataset.Assignments.Where(a => !a.IsPlaceholder).Select(a => a.TeacherCode).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            TeachersWithoutAssignments = dataset.TeachersWithoutAssignments.Count,
            LessonRequirements = input.Requirements.Count,
            PeriodsDemanded = input.PeriodsDemanded,
            PeriodsSchedulable = input.PeriodsSchedulable,
            WeeklyTeachingCapacity = dataset.Bell.WeeklyTeachingCapacity,
            LoadWarnings = dataset.LoadWarnings.ToList(),
            PreSolveFindings = findings.Select(f => $"[{f.RuleId}]{(f.Blocking ? " BLOCKING" : "")} {f.Message}").ToList(),
            DataConflicts = input.DataConflicts,
            WorkloadReconciliation = input.Workload
        };
        return (input, report);
    }

    public static TimetableResult Generate(SchoolDataset dataset, TimetableOptions options, CancellationToken cancellationToken = default)
    {
        var (input, _) = Prepare(dataset, options);
        return Generate(input, options, cancellationToken);
    }

    public static TimetableResult Generate(ResolvedInput input, TimetableOptions options, CancellationToken cancellationToken = default)
    {
        var findings = PreSolveAnalyzer.Analyze(input, options);
        var ctx = TimetableModelBuilder.Build(input.Dataset, input.Requirements, options);

        // A blocking pre-solve finding is a violated necessary condition: the model is provably infeasible and the finding
        // is the explanation. Skip the search (CP-SAT can need minutes to prove e.g. slot-pair parity infeasibility).
        var outcome = findings.Any(f => f.Blocking)
            ? SolveOutcome.ProvenInfeasible(ctx)
            : TimetableSolver.Solve(ctx, options.TimeLimitSeconds, options.Workers, options.RandomSeed, cancellationToken);

        IReadOnlyList<string> diagnosis = [];
        if (outcome.Status == Google.OrTools.Sat.CpSolverStatus.Infeasible && outcome.ProvenBy == "CP-SAT" && options.DiagnoseInfeasibility)
            diagnosis = InfeasibilityDiagnoser.Diagnose(input, options, cancellationToken);

        return ResultBuilder.Build(input, options, outcome, findings, diagnosis);
    }
}
