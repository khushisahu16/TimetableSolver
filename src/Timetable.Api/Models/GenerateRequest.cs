using System.ComponentModel.DataAnnotations;
using Timetable.Api.Services;
using Timetable.Core;

namespace Timetable.Api.Models;

/// <summary>Body of POST /api/timetable/load-data and /generate. Every field is optional.</summary>
public sealed class GenerateRequest
{
    /// <summary>CP-SAT time limit in seconds (default from configuration, 180).</summary>
    [Range(1, 3600)]
    public int? TimeLimitSeconds { get; set; }

    [Range(0, 64)]
    public int? Workers { get; set; }

    public int? Seed { get; set; }

    /// <summary>Never split block subjects beyond the odd period. Grade 6 then becomes INFEASIBLE (documented).</summary>
    public bool StrictBlocks { get; set; }

    /// <summary>Generic "English" teachers override UNASSIGNED-TT rows → Grade 11/12 INFEASIBLE demo (L1).</summary>
    public bool AliasOverridesPlaceholder { get; set; }

    /// <summary>"Reconcile" (default) or "Exclude".</summary>
    public string? ZeroWorkloadPolicy { get; set; }

    public bool IncludePrePrimary { get; set; }

    public bool SoftConstraints { get; set; } = true;

    public bool DiagnoseInfeasibility { get; set; } = true;

    /// <summary>Optional subset of section ids, e.g. ["class-10-lily","class-10-lavender"].</summary>
    public List<string>? SectionIds { get; set; }

    /// <summary>Re-read the dataset files before solving.</summary>
    public bool ReloadData { get; set; }

    public TimetableOptions ToOptions(TimetableApiOptions api)
    {
        var limit = Math.Min(TimeLimitSeconds ?? api.DefaultTimeLimitSeconds, api.MaxTimeLimitSeconds);
        return new TimetableOptions
        {
            TimeLimitSeconds = limit,
            Workers = Workers ?? 8,
            RandomSeed = Seed ?? 42,
            StrictBlocks = StrictBlocks,
            AliasOverridesPlaceholder = AliasOverridesPlaceholder,
            ZeroWorkload = string.Equals(ZeroWorkloadPolicy, "Exclude", StringComparison.OrdinalIgnoreCase)
                ? Core.ZeroWorkloadPolicy.Exclude
                : Core.ZeroWorkloadPolicy.Reconcile,
            IncludePrePrimary = IncludePrePrimary,
            SoftConstraints = SoftConstraints,
            DiagnoseInfeasibility = DiagnoseInfeasibility,
            SectionFilter = SectionIds is { Count: > 0 } ? SectionIds : null
        };
    }
}
