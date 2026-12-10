using Google.OrTools.Sat;
using Timetable.Core.Data;
using Timetable.Core.Domain;

namespace Timetable.Core.Constraints;

// ─────────────────────────────── Quotas & blocks ───────────────────────────────

/// <summary>H8 / B3b — each section-subject receives exactly periodsPerWeek: 2·Σblocks + Σsingles = ppw.</summary>
public sealed class H8WeeklyTotalsRule : HardRule
{
    public override string Id => "H8";
    public override string Description => "Weekly curriculum totals met exactly (strict cap, no over-placement — B3b)";

    public override void Apply(ModelContext ctx)
    {
        foreach (var r in ctx.Requirements)
            ctx.Add(Id, ctx.WeekCount(r.Index) == r.Item.PeriodsPerWeek);
    }
}

/// <summary>
/// H5 / B1 / B6 — block subjects (periodsPerDay ≥ 2) are placed as two consecutive non-break slots (a slot-pair).
/// Singles of a block subject are limited to the unavoidable odd period (ppw mod 2) plus Extra[k]·2 penalised splits
/// (Extra fixed to 0 in StrictBlocks mode). Two singles of the same block subject never share one pair.
/// </summary>
public sealed class H5BlockIntegrityRule : HardRule
{
    public override string Id => "H5";
    public override string Description => "Block subjects placed as consecutive non-break slot pairs, never as orphan singles (B1/B6)";

    public override void Apply(ModelContext ctx)
    {
        foreach (var r in ctx.Requirements.Where(r => r.Item.IsBlock))
        {
            var k = r.Index;
            var singles = new List<LinearExpr>();
            foreach (var d in ctx.Grid.Days)
            {
                foreach (var (a, b) in ctx.Grid.Pairs[d])
                {
                    singles.Add(ctx.Single(k, d, a));
                    singles.Add(ctx.Single(k, d, b));
                    ctx.Add(Id, ModelContext.Sum([ctx.Single(k, d, a), ctx.Single(k, d, b)]) <= 1);
                }
                // A teaching period outside any pair (possible with odd-length runs) can only take singles.
                foreach (var p in ctx.Grid.Periods[d].Where(p => ctx.PairIndexOf(d, p) < 0))
                    singles.Add(ctx.Single(k, d, p));
            }

            var extra = ctx.Extra(k)!;
            var baseSingles = r.Item.PeriodsPerWeek % 2;
            var sum = ModelContext.Sum(singles);
            ctx.Add(Id, sum - 2 * (LinearExpr)extra == baseSingles);
        }
    }
}

/// <summary>Non-block subjects (periodsPerDay = 1) never use block variables (none are created) — documented for completeness via H7.</summary>
public sealed class H7DailyMaxRule : HardRule
{
    public override string Id => "H7";
    public override string Description => "Daily maximum (periodsPerDay) per section-subject not exceeded";

    public override void Apply(ModelContext ctx)
    {
        foreach (var r in ctx.Requirements)
            foreach (var d in ctx.Grid.Days)
                ctx.Add(Id, ctx.DayCount(r.Index, d) <= r.Item.PeriodsPerDay);
    }
}

// ─────────────────────────────── Slots & teachers ───────────────────────────────

/// <summary>
/// H3 — one lesson per section per teaching slot. "≤ 1" rather than "= 1": slots whose curriculum demand has no real
/// teacher (UNASSIGNED-TT, missing assignment) stay FREE and are reported. When every item of a section is schedulable,
/// H8 (Σ = 52 = capacity) forces every slot to be filled, i.e. exactly one.
/// </summary>
public sealed class H3OneLessonPerSlotRule : HardRule
{
    public override string Id => "H3";
    public override string Description => "At most one lesson per section per teaching slot (exactly one when demand = capacity)";

    public override void Apply(ModelContext ctx)
    {
        foreach (var section in ctx.BySection())
            foreach (var (d, p) in ctx.Grid.AllSlots())
                ctx.Add(Id, ModelContext.Sum(section.Select(r => ctx.X(r.Index, d, p))) <= 1);
    }
}

/// <summary>H1 — a teacher teaches at most one section in any (day, period). Activity instructors are not booked (T6/AC8).</summary>
public sealed class H1TeacherNoDoubleBookingRule : HardRule
{
    public override string Id => "H1";
    public override string Description => "No teacher double-booked across sections at the same day/period";

    public override void Apply(ModelContext ctx)
    {
        var mergedMembers = MergedSectionsRule.NonMasterMembers(ctx);
        foreach (var teacher in ctx.Requirements.Where(r => r.IsTeacherBooked && !mergedMembers.Contains(r.Index)).GroupBy(r => r.Teacher!.Code))
        {
            if (teacher.Count() < 2) continue;
            foreach (var (d, p) in ctx.Grid.AllSlots())
                ctx.Add(Id, ModelContext.Sum(teacher.Select(r => ctx.X(r.Index, d, p))) <= 1);
        }
    }
}

/// <summary>H2 — teacher off-days / unavailable periods (overrides.json; empty in the source DB ⇒ fully available).</summary>
public sealed class H2TeacherAvailabilityRule : HardRule
{
    public override string Id => "H2";
    public override string Description => "Teacher off-days and unavailable periods respected";

    public override void Apply(ModelContext ctx)
    {
        foreach (var a in ctx.Dataset.Overrides.TeacherAvailability)
            foreach (var r in ctx.Requirements.Where(r => r.IsTeacherBooked && r.Teacher!.Code.Equals(a.TeacherCode, StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var d in a.OffDays.Where(ctx.Grid.Days.Contains))
                    foreach (var p in ctx.Grid.Periods[d]) ctx.Forbid(Id, r.Index, d, p);
                foreach (var s in a.UnavailableSlots.Where(s => ctx.Grid.Days.Contains(s.Day) && ctx.Grid.Periods[s.Day].Contains(s.Period)))
                    ctx.Forbid(Id, r.Index, s.Day, s.Period);
            }
    }
}

/// <summary>H6 — day restrictions ("ONLY ON …"): the subject may only appear on the listed days.</summary>
public sealed class H6DayRestrictionRule : HardRule
{
    public override string Id => "H6";
    public override string Description => "Day restrictions (ONLY ON specific days) honoured";

    public override void Apply(ModelContext ctx)
    {
        foreach (var rule in ctx.Dataset.Overrides.DayRestrictions)
            foreach (var r in ctx.Requirements.Where(r => TextUtil.SameName(r.Section.CurriculumKey, rule.CurriculumKey) && TextUtil.SameName(r.Item.Name, rule.Subject)))
                foreach (var d in ctx.Grid.Days.Where(d => !rule.Days.Contains(d)))
                    foreach (var p in ctx.Grid.Periods[d]) ctx.Forbid(Id, r.Index, d, p);
    }
}

/// <summary>H9 / AC1 — activity fixedSlots: the item may only be placed in the listed (day, period) cells.</summary>
public sealed class H9FixedSlotsRule : HardRule
{
    public override string Id => "H9";
    public override string Description => "Activity fixedSlots respected when present in data";

    public override void Apply(ModelContext ctx)
    {
        foreach (var rule in ctx.Dataset.Overrides.FixedSlots)
        {
            var allowed = rule.Slots.Select(s => (s.Day, s.Period)).ToHashSet();
            foreach (var r in ctx.Requirements.Where(r => TextUtil.SameName(r.Section.CurriculumKey, rule.CurriculumKey) && TextUtil.SameName(r.Item.Name, rule.Subject)))
                foreach (var (d, p) in ctx.Grid.AllSlots().Where(s => !allowed.Contains(s)))
                    ctx.Forbid(Id, r.Index, d, p);
        }
    }
}

// ─────────────────────────────── Games & Library ───────────────────────────────

/// <summary>G1 — Games and Library never in the first slot-pair (periods 1–2) of any day.</summary>
public sealed class G1GamesLibraryNotFirstPairRule : HardRule
{
    public override string Id => "G1";
    public override string Description => "Games and Library not in the first slot pair (periods 1–2)";

    public override void Apply(ModelContext ctx)
    {
        foreach (var r in ctx.Requirements.Where(r => ModelContext.IsGames(r) || ModelContext.IsLibrary(r)))
            foreach (var d in ctx.Grid.Days)
                foreach (var p in ctx.Grid.FirstPair(d))
                    ctx.Forbid(Id, r.Index, d, p);
    }
}

/// <summary>
/// G2 — Class 11 &amp; 12: Games and Library cannot both appear on the same day. An item named "Games / Library" counts as
/// both, so it cannot share a day with any other Games or Library item.
/// </summary>
public sealed class G2SeniorGamesLibrarySameDayRule : HardRule
{
    public override string Id => "G2";
    public override string Description => "Class 11 & 12: Games and Library not on the same day";

    public override void Apply(ModelContext ctx)
    {
        foreach (var section in ctx.BySection().Where(s => s.First().Section.ClassNumber is 11 or 12))
        {
            var games = section.Where(ModelContext.IsGames).ToList();
            var library = section.Where(ModelContext.IsLibrary).ToList();
            foreach (var g in games)
                foreach (var l in library.Where(l => l.Index != g.Index))
                {
                    if (g.Index > l.Index && ModelContext.IsLibrary(g) && ModelContext.IsGames(l)) continue; // symmetric pair already added
                    foreach (var d in ctx.Grid.Days)
                        ctx.Add(Id, ModelContext.Sum([ctx.DayUsed(g.Index, d), ctx.DayUsed(l.Index, d)]) <= 1);
                }
        }
    }
}

// ─────────────────────────────── Layout ───────────────────────────────

/// <summary>L1 — subjects sharing the same first word (English Language / English Literature) cannot share a day.</summary>
public sealed class L1SameFirstWordDayRule : HardRule
{
    public override string Id => "L1";
    public override string Description => "Same-first-word subjects cannot share a day (per section)";

    public override void Apply(ModelContext ctx)
    {
        foreach (var section in ctx.BySection())
            foreach (var group in section.GroupBy(r => TextUtil.FirstWord(r.Item.Name)).Where(g => g.Count() > 1))
                foreach (var d in ctx.Grid.Days)
                    ctx.Add(Id, ModelContext.Sum(group.Select(r => (LinearExpr)ctx.DayUsed(r.Index, d))) <= 1);
    }
}

/// <summary>L2 — a subject cannot occupy both the last slot before a break and the first slot after it.</summary>
public sealed class L2NoBreakCrossingRule : HardRule
{
    public override string Id => "L2";
    public override string Description => "Subject cannot span last slot before a break and first slot after it";

    public override void Apply(ModelContext ctx)
    {
        foreach (var r in ctx.Requirements)
            foreach (var d in ctx.Grid.Days)
            {
                var periods = ctx.Grid.Periods[d];
                foreach (var p in ctx.Grid.BreakAfter[d])
                {
                    var i = periods.ToList().IndexOf(p);
                    if (i < 0 || i + 1 >= periods.Count) continue;
                    ctx.Add(Id, ModelContext.Sum([ctx.X(r.Index, d, p), ctx.X(r.Index, d, periods[i + 1])]) <= 1);
                }
            }
    }
}

/// <summary>L3 — at most 3 consecutive slots of the same subject; breaks interrupt the count (windows of 4 inside a run).</summary>
public sealed class L3MaxConsecutiveRule : HardRule
{
    public const int MaxRun = 3;
    public override string Id => "L3";
    public override string Description => "Max 3 consecutive slots with the same subject (breaks interrupt the count)";

    public override void Apply(ModelContext ctx)
    {
        foreach (var r in ctx.Requirements.Where(r => r.Item.PeriodsPerDay > MaxRun)) // ppd ≤ 3 already implies it via H7
            foreach (var d in ctx.Grid.Days)
                foreach (var run in ctx.Grid.Runs(d))
                    for (var i = 0; i + MaxRun < run.Count; i++)
                        ctx.Add(Id, ModelContext.Sum(run.Skip(i).Take(MaxRun + 1).Select(p => ctx.X(r.Index, d, p))) <= MaxRun);
    }
}

/// <summary>B4 — two single-period subjects sharing the same first word cannot be paired in one slot-pair.</summary>
public sealed class B4NoSameFirstWordPairingRule : HardRule
{
    public override string Id => "B4";
    public override string Description => "Two single-period subjects with the same first word cannot share one slot-pair";

    public override void Apply(ModelContext ctx)
    {
        foreach (var section in ctx.BySection())
            foreach (var group in section.GroupBy(r => TextUtil.FirstWord(r.Item.Name)).Where(g => g.Count() > 1))
            {
                var items = group.ToList();
                foreach (var d in ctx.Grid.Days)
                    foreach (var (a, b) in ctx.Grid.Pairs[d])
                        for (var i = 0; i < items.Count; i++)
                            for (var j = 0; j < items.Count; j++)
                                if (i != j)
                                    ctx.Add(Id, ModelContext.Sum([ctx.Single(items[i].Index, d, a), ctx.Single(items[j].Index, d, b)]) <= 1);
            }
    }
}

/// <summary>M1–M5 — merged sections mirror the master section's schedule for the merged subject.</summary>
public sealed class MergedSectionsRule : HardRule
{
    public override string Id => "M1";
    public override string Description => "Merged sections mirror the master section schedule for a subject";

    public static HashSet<int> NonMasterMembers(ModelContext ctx)
    {
        var result = new HashSet<int>();
        foreach (var (_, members) in Groups(ctx))
            foreach (var m in members.Skip(1)) result.Add(m.Index);
        return result;
    }

    private static IEnumerable<(MergeRule Rule, List<LessonRequirement> Members)> Groups(ModelContext ctx)
    {
        foreach (var rule in ctx.Dataset.Overrides.MergedSections)
        {
            var members = rule.SectionIds
                .Select(id => ctx.Requirements.FirstOrDefault(r => r.Section.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && TextUtil.SameName(r.Item.Name, rule.Subject)))
                .ToList();
            if (members.Count >= 2 && members.All(m => m is not null))
                yield return (rule, members.Select(m => m!).ToList());
        }
    }

    public override void Apply(ModelContext ctx)
    {
        foreach (var (_, members) in Groups(ctx))
        {
            var master = members[0];
            foreach (var m in members.Skip(1))
                foreach (var d in ctx.Grid.Days)
                {
                    foreach (var p in ctx.Grid.Periods[d])
                        ctx.Add(Id, ctx.Single(m.Index, d, p) - (LinearExpr)ctx.Single(master.Index, d, p) == 0);
                    for (var j = 0; j < ctx.Grid.Pairs[d].Count; j++)
                        if (ctx.Block(m.Index, d, j) is { } bm && ctx.Block(master.Index, d, j) is { } bs)
                            ctx.Add(Id, bm - (LinearExpr)bs == 0);
                }
        }
    }
}
