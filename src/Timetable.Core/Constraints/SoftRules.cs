using Google.OrTools.Sat;
using Timetable.Core.Data;
using Timetable.Core.Domain;

namespace Timetable.Core.Constraints;

/// <summary>PR-MATH — prefer Mathematics in the morning (periods before lunch; 1–4 on every day of this bell schedule).</summary>
public sealed class PrMathMorningRule : SoftRule
{
    public override string Id => "PR-MATH";
    public override string Description => "Prefer Mathematics in morning periods (before lunch)";

    public override void Apply(ModelContext ctx)
    {
        var weight = RuleWeights.Get(ctx, Id, 10);
        foreach (var r in ctx.Requirements.Where(r => TextUtil.FirstWord(r.Item.Name) == "mathematics"))
            foreach (var d in ctx.Grid.Days)
                foreach (var p in ctx.Grid.Periods[d].Where(p => !ctx.Grid.Morning[d].Contains(p)))
                    ctx.AddPenalty(Id, Description, weight, ctx.X(r.Index, d, p));
    }
}

/// <summary>
/// DB-RULE (school scheduling_rules) — at most one Games and at most one Library period per section per day.
/// With periodsPerDay = 2 the production engine places these as blocks (A1), so the rule is soft here: every
/// period beyond the first on a day costs the weight from scheduling-rules.json.
/// </summary>
public sealed class GamesLibraryDailyRule : SoftRule
{
    public override string Id => "DB-GL-DAILY";
    public override string Description => "At most one Games / one Library period per section per day";

    public override void Apply(ModelContext ctx)
    {
        var weight = RuleWeights.Get(ctx, "max_one_games_per_day", 8);
        foreach (var section in ctx.BySection())
            foreach (var (kind, items) in new[] { ("Games", section.Where(ModelContext.IsGames).ToList()), ("Library", section.Where(ModelContext.IsLibrary).ToList()) })
            {
                if (items.Count == 0) continue;
                foreach (var d in ctx.Grid.Days)
                {
                    var count = ModelContext.Sum(items.Select(r => ctx.DayCount(r.Index, d)));
                    var over = ctx.Model.NewIntVar(0, ctx.Grid.Periods[d].Count, $"over_{kind}_{section.Key}_{(int)d}");
                    ctx.Model.Add(over >= count - 1);
                    ctx.AddPenalty(Id, $"More than one {kind} period on a day", weight, over);
                }
            }
    }
}

/// <summary>DB-RULE — maximum two consecutive Games periods (windows of 3 inside an unbroken run).</summary>
public sealed class GamesMaxTwoConsecutiveRule : SoftRule
{
    public override string Id => "DB-GAMES-RUN";
    public override string Description => "Maximum two consecutive Games periods";

    public override void Apply(ModelContext ctx)
    {
        var weight = RuleWeights.Get(ctx, "max_two_consecutive_games", 8);
        foreach (var section in ctx.BySection())
        {
            var games = section.Where(ModelContext.IsGames).ToList();
            if (games.Count == 0) continue;
            foreach (var d in ctx.Grid.Days)
                foreach (var run in ctx.Grid.Runs(d))
                    for (var i = 0; i + 2 < run.Count; i++)
                    {
                        var window = ModelContext.Sum(run.Skip(i).Take(3).SelectMany(p => games.Select(g => ctx.X(g.Index, d, p))));
                        var excess = ctx.Model.NewBoolVar($"gr_{section.Key}_{(int)d}_{i}");
                        ctx.Model.Add(window <= 2 + (LinearExpr)excess);
                        ctx.AddPenalty(Id, Description, weight, excess);
                    }
        }
    }
}

/// <summary>Force-fill parity — each extra block split (H5 relaxation) costs SplitBlockPenalty. Always on unless StrictBlocks.</summary>
public sealed class SplitBlockPenaltyRule : SoftRule
{
    public override string Id => "H5-SPLIT";
    public override string Description => "Penalty per block subject split into two singles beyond the odd period (production force-fill equivalent)";

    public override void Apply(ModelContext ctx)
    {
        if (ctx.Options.StrictBlocks) return;
        foreach (var r in ctx.Requirements.Where(r => r.Item.IsBlock))
            ctx.AddPenalty(Id, Description, ctx.Options.SplitBlockPenalty, ctx.Extra(r.Index)!);
    }
}

internal static class RuleWeights
{
    /// <summary>Penalty weight from scheduling-rules.json (matched by id or code), falling back to the documented default.</summary>
    public static int Get(ModelContext ctx, string idOrCode, int fallback) =>
        ctx.Dataset.Rules.FirstOrDefault(r => r.Tier == "soft" && (r.Id == idOrCode || r.Code == idOrCode))?.PenaltyWeight ?? fallback;
}
