namespace Timetable.Core;

public enum ZeroWorkloadPolicy
{
    /// <summary>
    /// Default. The teacher is still formally assigned (T2); the row's workload_per_week = 0 is a data-entry gap, so the
    /// weekly demand is taken from the curriculum (H8). Every such row is reported as ZERO_WORKLOAD.
    /// </summary>
    Reconcile,

    /// <summary>Strict H10: zero-workload rows are dropped; the subject is then unschedulable unless another teacher covers it.</summary>
    Exclude
}

/// <summary>All knobs for one generation run. Defaults reproduce the documented submission run.</summary>
public sealed class TimetableOptions
{
    /// <summary>CP-SAT wall-clock limit. The best solution found so far is returned when it is reached.</summary>
    public int TimeLimitSeconds { get; set; } = 180;

    /// <summary>CP-SAT parallel search workers (0 = let OR-Tools decide).</summary>
    public int Workers { get; set; } = 8;

    public int RandomSeed { get; set; } = 42;

    /// <summary>
    /// Strict H5/B1: block subjects may only be split for the unavoidable odd period (ppw % 2).
    /// When false (default) a block may additionally be split at a heavy penalty — the CP-SAT equivalent of the production
    /// engine's force-fill pass (§14 "block subjects can be placed as singles in force-fill"). Every split is reported.
    /// </summary>
    public bool StrictBlocks { get; set; }

    /// <summary>
    /// When true, a generic alias teacher (e.g. "English") overrides an explicit UNASSIGNED-TT placeholder row for the specific
    /// subject (e.g. "English Language"). Off by default (placeholders win). Turning it on reproduces an INFEASIBLE scenario.
    /// </summary>
    public bool AliasOverridesPlaceholder { get; set; }

    public ZeroWorkloadPolicy ZeroWorkload { get; set; } = ZeroWorkloadPolicy.Reconcile;

    /// <summary>P4: production excludes Pre-Primary. No curriculum exists for those classes in the dataset.</summary>
    public bool IncludePrePrimary { get; set; }

    /// <summary>Enable the Tier-3 objective (PR-MATH, Games/Library DB rules, split-block penalty).</summary>
    public bool SoftConstraints { get; set; } = true;

    /// <summary>When the main solve is INFEASIBLE, run the per-section / per-rule diagnosis solves.</summary>
    public bool DiagnoseInfeasibility { get; set; } = true;

    /// <summary>Penalty per extra split block (only used when StrictBlocks = false).</summary>
    public int SplitBlockPenalty { get; set; } = 100;

    /// <summary>Optional: restrict the run to these section ids (handy for quick experiments).</summary>
    public IReadOnlyList<string>? SectionFilter { get; set; }

    public void Validate()
    {
        if (TimeLimitSeconds is < 1 or > 3600) throw new ArgumentOutOfRangeException(nameof(TimeLimitSeconds), "Must be 1–3600 seconds.");
        if (Workers is < 0 or > 64) throw new ArgumentOutOfRangeException(nameof(Workers), "Must be 0–64.");
        if (SplitBlockPenalty < 0) throw new ArgumentOutOfRangeException(nameof(SplitBlockPenalty));
    }
}
