using Google.OrTools.Sat;
using Timetable.Core.Domain;

namespace Timetable.Core.Constraints;

/// <summary>Builds the CpModel: variables (ModelContext) → hard rules → soft objective.</summary>
public static class TimetableModelBuilder
{
    /// <summary>All hard rules in application order. Ids match Timetable-Engine-Rules.md.</summary>
    public static IReadOnlyList<HardRule> HardRules { get; } =
    [
        new H8WeeklyTotalsRule(),
        new H5BlockIntegrityRule(),
        new H7DailyMaxRule(),
        new H3OneLessonPerSlotRule(),
        new H1TeacherNoDoubleBookingRule(),
        new H2TeacherAvailabilityRule(),
        new H6DayRestrictionRule(),
        new H9FixedSlotsRule(),
        new G1GamesLibraryNotFirstPairRule(),
        new G2SeniorGamesLibrarySameDayRule(),
        new L1SameFirstWordDayRule(),
        new L2NoBreakCrossingRule(),
        new L3MaxConsecutiveRule(),
        new B4NoSameFirstWordPairingRule(),
        new MergedSectionsRule()
    ];

    public static IReadOnlyList<SoftRule> SoftRules { get; } =
    [
        new PrMathMorningRule(),
        new GamesLibraryDailyRule(),
        new GamesMaxTwoConsecutiveRule(),
        new SplitBlockPenaltyRule()
    ];

    public static ModelContext Build(
        SchoolDataset dataset,
        IReadOnlyList<LessonRequirement> requirements,
        TimetableOptions options,
        IReadOnlySet<string>? disabledRules = null)
    {
        // Requirement.Index must equal its position — re-index when a subset (diagnosis) is passed in.
        var reqs = requirements.Select((r, i) => r.Index == i ? r : r with { Index = i }).ToList();
        var ctx = new ModelContext(dataset, reqs, options, disabledRules ?? new HashSet<string>());

        foreach (var rule in HardRules.Where(r => ctx.IsEnabled(r.Id)))
            rule.Apply(ctx);

        // Split-block penalty is part of the H5 model even when the rest of the objective is off.
        IEnumerable<SoftRule> soft = options.SoftConstraints ? SoftRules : SoftRules.OfType<SplitBlockPenaltyRule>();
        foreach (var rule in soft.Where(r => ctx.IsEnabled(r.Id)))
            rule.Apply(ctx);

        if (ctx.Penalties.Count > 0)
        {
            var objective = LinearExpr.NewBuilder();
            foreach (var (_, _, weight, term) in ctx.Penalties) objective.AddTerm(term, weight);
            ctx.Model.Minimize(objective);
        }

        return ctx;
    }
}
