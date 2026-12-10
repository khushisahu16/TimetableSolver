using System.Diagnostics;
using Google.OrTools.Sat;
using Timetable.Core.Constraints;
using Timetable.Core.Domain;

namespace Timetable.Core.Solver;

/// <summary>One placed period: requirement k at (day, period). IsBlock = part of a two-period block.</summary>
public sealed record Placement(LessonRequirement Requirement, WeekDay Day, int Period, bool IsBlock);

public sealed class SolveOutcome
{
    public required CpSolverStatus Status { get; init; }
    public required long WallTimeMs { get; init; }
    public double? ObjectiveValue { get; init; }
    public double? BestBound { get; init; }
    public required int Variables { get; init; }
    public required int Constraints { get; init; }
    public required IReadOnlyDictionary<string, int> ConstraintsByRule { get; init; }
    public required IReadOnlyList<Placement> Placements { get; init; }
    public required IReadOnlyList<(string RuleId, string Description, int Weight, long Value)> PenaltyValues { get; init; }
    public required int ExtraSplits { get; init; }
    public string? ModelValidationError { get; init; }

    /// <summary>"CP-SAT", or "pre-solve analysis" when a necessary condition already proved infeasibility.</summary>
    public string ProvenBy { get; init; } = "CP-SAT";

    public static SolveOutcome ProvenInfeasible(ModelContext ctx) => new()
    {
        Status = CpSolverStatus.Infeasible, WallTimeMs = 0, Variables = ctx.Model.Model.Variables.Count,
        Constraints = ctx.Model.Model.Constraints.Count, ConstraintsByRule = ctx.ConstraintCounts,
        Placements = [], PenaltyValues = [], ExtraSplits = 0, ProvenBy = "pre-solve analysis"
    };

    public bool HasSolution => Status is CpSolverStatus.Optimal or CpSolverStatus.Feasible;

    public string StatusName => Status switch
    {
        CpSolverStatus.Optimal => "OPTIMAL",
        CpSolverStatus.Feasible => "FEASIBLE",
        CpSolverStatus.Infeasible => "INFEASIBLE",
        CpSolverStatus.ModelInvalid => "MODEL_INVALID",
        _ => "UNKNOWN"
    };
}

/// <summary>Runs CP-SAT on a built model and extracts the placements.</summary>
public static class TimetableSolver
{
    public static SolveOutcome Solve(ModelContext ctx, int timeLimitSeconds, int workers, int seed, CancellationToken cancellationToken = default)
    {
        var validation = ctx.Model.Validate();
        if (!string.IsNullOrEmpty(validation))
        {
            return new SolveOutcome
            {
                Status = CpSolverStatus.ModelInvalid, WallTimeMs = 0, Variables = ctx.Model.Model.Variables.Count,
                Constraints = ctx.Model.Model.Constraints.Count, ConstraintsByRule = ctx.ConstraintCounts,
                Placements = [], PenaltyValues = [], ExtraSplits = 0, ModelValidationError = validation
            };
        }

        var solver = new CpSolver
        {
            StringParameters = string.Join(' ',
                $"max_time_in_seconds:{timeLimitSeconds}",
                workers > 0 ? $"num_workers:{workers}" : "",
                $"random_seed:{seed}",
                "log_search_progress:false").Trim()
        };

        var sw = Stopwatch.StartNew();
        using var registration = cancellationToken.Register(() => solver.StopSearch());
        var status = solver.Solve(ctx.Model);
        sw.Stop();

        var placements = new List<Placement>();
        var penalties = new List<(string, string, int, long)>();
        var extraSplits = 0;

        if (status is CpSolverStatus.Optimal or CpSolverStatus.Feasible)
        {
            foreach (var r in ctx.Requirements)
            {
                foreach (var d in ctx.Grid.Days)
                {
                    foreach (var p in ctx.Grid.Periods[d])
                        if (solver.BooleanValue(ctx.Single(r.Index, d, p)))
                            placements.Add(new Placement(r, d, p, false));

                    for (var j = 0; j < ctx.Grid.Pairs[d].Count; j++)
                        if (ctx.Block(r.Index, d, j) is { } b && solver.BooleanValue(b))
                        {
                            var (first, second) = ctx.Grid.Pairs[d][j];
                            placements.Add(new Placement(r, d, first, true));
                            placements.Add(new Placement(r, d, second, true));
                        }
                }
                if (ctx.Extra(r.Index) is { } e) extraSplits += (int)solver.Value(e);
            }

            penalties.AddRange(ctx.Penalties.Select(p => (p.RuleId, p.Description, p.Weight, solver.Value(p.Term))));
        }

        return new SolveOutcome
        {
            Status = status,
            WallTimeMs = sw.ElapsedMilliseconds,
            ObjectiveValue = status is CpSolverStatus.Optimal or CpSolverStatus.Feasible && ctx.Penalties.Count > 0 ? solver.ObjectiveValue : null,
            BestBound = status is CpSolverStatus.Optimal or CpSolverStatus.Feasible && ctx.Penalties.Count > 0 ? solver.BestObjectiveBound : null,
            Variables = ctx.Model.Model.Variables.Count,
            Constraints = ctx.Model.Model.Constraints.Count,
            ConstraintsByRule = ctx.ConstraintCounts,
            Placements = placements,
            PenaltyValues = penalties,
            ExtraSplits = extraSplits
        };
    }
}
