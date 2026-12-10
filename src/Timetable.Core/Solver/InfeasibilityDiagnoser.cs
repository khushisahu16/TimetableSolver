using Google.OrTools.Sat;
using Timetable.Core.Constraints;
using Timetable.Core.Data;

namespace Timetable.Core.Solver;

/// <summary>
/// Explains an INFEASIBLE result (AC-7) with small follow-up solves:
///  1. Solve every section on its own (cross-section teacher sharing removed). Sections infeasible in isolation are
///     re-solved with one rule family disabled at a time to name the rule that makes them impossible.
///  2. If every section is feasible alone, the conflict is cross-section: re-solve the whole school without H1 to
///     confirm teacher sharing is the cause and list the most loaded shared teachers.
/// </summary>
public static class InfeasibilityDiagnoser
{
    private static readonly string[] Relaxable = ["L1", "G1", "G2", "H5", "H7", "L2", "B4", "H6", "H9", "H2", "M1"];

    public static List<string> Diagnose(ResolvedInput input, TimetableOptions options, CancellationToken ct = default)
    {
        var messages = new List<string>();
        var perSectionLimit = Math.Clamp(options.TimeLimitSeconds / 20, 3, 15);
        var infeasibleSections = new List<string>();

        foreach (var group in input.Requirements.GroupBy(r => r.Section.Id))
        {
            if (ct.IsCancellationRequested) break;
            var reqs = group.ToList();
            var section = reqs[0].Section;
            var status = Run(input, reqs, options, perSectionLimit, null, ct);
            if (status != CpSolverStatus.Infeasible) continue;

            infeasibleSections.Add(section.Id);
            var culprits = new List<string>();
            foreach (var rule in Relaxable)
            {
                // Relaxing H5 means allowing penalised splits even when StrictBlocks is on.
                var relaxedOptions = rule == "H5" ? Clone(options, strictBlocks: false) : options;
                var disabled = rule == "H5" ? new HashSet<string>() : new HashSet<string> { rule };
                if (rule == "H5" && !options.StrictBlocks) continue;
                if (Run(input, reqs, relaxedOptions, perSectionLimit, disabled, ct) is CpSolverStatus.Optimal or CpSolverStatus.Feasible)
                    culprits.Add(rule);
            }

            messages.Add(culprits.Count > 0
                ? $"{section.DisplayName} is infeasible even on its own; it becomes feasible when rule {string.Join(" or ", culprits)} is relaxed."
                : $"{section.DisplayName} is infeasible even on its own; no single rule relaxation fixes it (combination of curriculum quotas and layout rules).");
        }

        if (infeasibleSections.Count == 0 && !ct.IsCancellationRequested)
        {
            var withoutH1 = Run(input, input.Requirements, options, Math.Max(10, options.TimeLimitSeconds / 4), new HashSet<string> { "H1" }, ct);
            if (withoutH1 is CpSolverStatus.Optimal or CpSolverStatus.Feasible)
            {
                var top = input.Requirements.Where(r => r.IsTeacherBooked)
                    .GroupBy(r => r.Teacher!)
                    .Select(g => (Teacher: g.Key, Load: g.Sum(r => r.Item.PeriodsPerWeek), Sections: g.Select(r => r.Section.Id).Distinct().Count()))
                    .Where(x => x.Sections > 1)
                    .OrderByDescending(x => x.Load).Take(5);
                messages.Add("Every section is feasible on its own and the whole school is feasible without H1, so the conflict comes from teachers shared across " +
                             "sections (H1). Most loaded shared teachers: " +
                             string.Join("; ", top.Select(x => $"{x.Teacher.Code} ({x.Teacher.Name}) {x.Load} periods over {x.Sections} sections")) + ".");
            }
            else if (withoutH1 == CpSolverStatus.Infeasible)
            {
                messages.Add("Every section is feasible on its own, but the school is infeasible even without H1 — check merged-section (M1) and override rules.");
            }
            else
            {
                messages.Add("Diagnosis inconclusive within the time limit (solver returned UNKNOWN). Increase timeLimitSeconds.");
            }
        }

        return messages;
    }

    private static CpSolverStatus Run(ResolvedInput input, IReadOnlyList<Domain.LessonRequirement> reqs, TimetableOptions options, int seconds, IReadOnlySet<string>? disabled, CancellationToken ct)
    {
        var diagOptions = Clone(options, softConstraints: false);
        var ctx = TimetableModelBuilder.Build(input.Dataset, reqs, diagOptions, disabled);
        return TimetableSolver.Solve(ctx, seconds, options.Workers, options.RandomSeed, ct).Status;
    }

    private static TimetableOptions Clone(TimetableOptions o, bool? strictBlocks = null, bool? softConstraints = null) => new()
    {
        TimeLimitSeconds = o.TimeLimitSeconds,
        Workers = o.Workers,
        RandomSeed = o.RandomSeed,
        StrictBlocks = strictBlocks ?? o.StrictBlocks,
        AliasOverridesPlaceholder = o.AliasOverridesPlaceholder,
        ZeroWorkload = o.ZeroWorkload,
        IncludePrePrimary = o.IncludePrePrimary,
        SoftConstraints = softConstraints ?? o.SoftConstraints,
        DiagnoseInfeasibility = false,
        SplitBlockPenalty = o.SplitBlockPenalty,
        SectionFilter = o.SectionFilter
    };
}
