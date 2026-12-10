using Timetable.Core.Constraints;
using Timetable.Core.Data;
using Timetable.Core.Domain;
using Timetable.Core.Solver;

namespace Timetable.Core.Reporting;

/// <summary>
/// Re-checks every hard rule on the extracted timetable WITHOUT using the CP model — an independent proof that the
/// output is valid, and the source of the "validation" block in the JSON. Also recomputes the soft penalty so it can be
/// compared with the solver's objective value.
/// </summary>
public static class SolutionValidator
{
    public static ValidationReport Validate(ResolvedInput input, IReadOnlyList<Placement> placements, TimetableOptions options)
    {
        var grid = new SlotGrid(input.Dataset.Bell);
        var checks = new List<RuleCheck>();
        var ds = input.Dataset;

        RuleCheck Check(string id, string description, IEnumerable<string> violations)
        {
            var list = violations.ToList();
            var c = new RuleCheck { RuleId = id, Description = description, Passed = list.Count == 0, Violations = list.Count, Samples = list.Take(5).ToList() };
            checks.Add(c);
            return c;
        }

        var bySectionSlot = placements.GroupBy(p => (p.Requirement.Section.Id, p.Day, p.Period)).ToList();
        var byReq = placements.GroupBy(p => p.Requirement.Index).ToDictionary(g => g.Key, g => g.ToList());

        Check("H1", "No teacher double-booked", placements
            .Where(p => p.Requirement.IsTeacherBooked && !MergedMember(ds, p.Requirement))
            .GroupBy(p => (p.Requirement.Teacher!.Code, p.Day, p.Period)).Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Code} at {g.Key.Day} P{g.Key.Period}: {string.Join(", ", g.Select(p => p.Requirement.Section.DisplayName))}"));

        Check("H2", "Teacher availability respected", placements.Where(p => p.Requirement.IsTeacherBooked).Where(p =>
                ds.Overrides.TeacherAvailability.Any(a => a.TeacherCode.Equals(p.Requirement.Teacher!.Code, StringComparison.OrdinalIgnoreCase)
                    && (a.OffDays.Contains(p.Day) || a.UnavailableSlots.Contains(new SlotRef(p.Day, p.Period)))))
            .Select(p => $"{p.Requirement.Teacher!.Code} at {p.Day} P{p.Period}"));

        Check("H3", "One lesson per section per slot", bySectionSlot.Where(g => g.Count() > 1)
            .Select(g => $"{g.First().Requirement.Section.DisplayName} {g.Key.Day} P{g.Key.Period}: {string.Join(", ", g.Select(p => p.Requirement.Item.Name))}"));

        Check("H4", "No lessons in break periods", placements.Where(p => !grid.Periods[p.Day].Contains(p.Period))
            .Select(p => $"{p.Requirement.Section.DisplayName} {p.Day} P{p.Period}"));

        Check("H6", "Day restrictions honoured", placements.Where(p => ds.Overrides.DayRestrictions.Any(r =>
                TextUtil.SameName(r.CurriculumKey, p.Requirement.Section.CurriculumKey) && TextUtil.SameName(r.Subject, p.Requirement.Item.Name) && !r.Days.Contains(p.Day)))
            .Select(p => $"{p.Requirement.Key} on {p.Day}"));

        Check("H7", "Daily max per subject", placements.GroupBy(p => (p.Requirement.Index, p.Day))
            .Where(g => g.Count() > g.First().Requirement.Item.PeriodsPerDay)
            .Select(g => $"{g.First().Requirement.Key} {g.Key.Day}: {g.Count()} > {g.First().Requirement.Item.PeriodsPerDay}"));

        Check("H8", "Weekly totals met exactly", input.Requirements
            .Where(r => (byReq.TryGetValue(r.Index, out var l) ? l.Count : 0) != r.Item.PeriodsPerWeek)
            .Select(r => $"{r.Key}: {(byReq.TryGetValue(r.Index, out var l) ? l.Count : 0)}/{r.Item.PeriodsPerWeek}"));

        Check("H9", "Fixed slots respected", placements.Where(p => ds.Overrides.FixedSlots.Any(f =>
                TextUtil.SameName(f.CurriculumKey, p.Requirement.Section.CurriculumKey) && TextUtil.SameName(f.Subject, p.Requirement.Item.Name)
                && !f.Slots.Contains(new SlotRef(p.Day, p.Period))))
            .Select(p => $"{p.Requirement.Key} at {p.Day} P{p.Period}"));

        Check("H10/DATA-1/T2", "Only formally assigned real teachers; no UNASSIGNED-TT or zero-demand lessons", placements
            .Where(p => p.Requirement.Item.PeriodsPerWeek <= 0 || (!p.Requirement.Item.IsActivity && (p.Requirement.Teacher is null || p.Requirement.Teacher.Code == Teacher.PlaceholderCode)))
            .Select(p => p.Requirement.Key));

        // H5/B1: block placements must cover exactly one B2 slot-pair; singles limited to ppw%2 (+ penalised splits).
        var blockViolations = new List<string>();
        var splitCount = 0;
        foreach (var r in input.Requirements.Where(r => r.Item.IsBlock))
        {
            var list = byReq.GetValueOrDefault(r.Index) ?? [];
            foreach (var day in list.Where(p => p.IsBlock).GroupBy(p => p.Day))
            {
                var periods = day.Select(p => p.Period).OrderBy(p => p).ToList();
                if (periods.Count != 2 || !grid.Pairs[day.Key].Contains((periods[0], periods[1])))
                    blockViolations.Add($"{r.Key} {day.Key}: block cells {string.Join(",", periods)} are not one consecutive non-break pair");
            }
            var singles = list.Count(p => !p.IsBlock);
            var extra = (singles - r.Item.PeriodsPerWeek % 2) / 2;
            splitCount += Math.Max(0, extra);
            if (singles < r.Item.PeriodsPerWeek % 2 || (singles - r.Item.PeriodsPerWeek % 2) % 2 != 0)
                blockViolations.Add($"{r.Key}: {singles} singles inconsistent with {r.Item.PeriodsPerWeek} ppw");
            if (options.StrictBlocks && extra > 0)
                blockViolations.Add($"{r.Key}: {extra} split block(s) in StrictBlocks mode");
            foreach (var d in list.Where(p => !p.IsBlock).GroupBy(p => p.Day))
            {
                var ps = d.Select(p => p.Period).ToHashSet();
                if (grid.Pairs[d.Key].Any(pair => ps.Contains(pair.First) && ps.Contains(pair.Second)))
                    blockViolations.Add($"{r.Key} {d.Key}: two singles in one pair");
            }
        }
        Check("H5/B1", "Block subjects in consecutive non-break pairs; singles only for odd quota or reported splits", blockViolations);

        Check("G1", "Games/Library not in first slot pair", placements
            .Where(p => (ModelContext.IsGames(p.Requirement) || ModelContext.IsLibrary(p.Requirement)) && grid.FirstPair(p.Day).Contains(p.Period))
            .Select(p => $"{p.Requirement.Key} {p.Day} P{p.Period}"));

        Check("G2", "Class 11/12: Games and Library not on the same day", placements
            .Where(p => p.Requirement.Section.ClassNumber is 11 or 12)
            .GroupBy(p => (p.Requirement.Section.Id, p.Day))
            .Where(g =>
            {
                var items = g.Select(p => p.Requirement).DistinctBy(r => r.Index).ToList();
                return items.Any(a => ModelContext.IsGames(a) && items.Any(b => b.Index != a.Index && ModelContext.IsLibrary(b)));
            })
            .Select(g => $"{g.First().Requirement.Section.DisplayName} {g.Key.Day}"));

        Check("L1", "Same-first-word subjects not on the same day", placements
            .GroupBy(p => (p.Requirement.Section.Id, p.Day, Word: TextUtil.FirstWord(p.Requirement.Item.Name)))
            .Where(g => g.Select(p => p.Requirement.Index).Distinct().Count() > 1)
            .Select(g => $"{g.First().Requirement.Section.DisplayName} {g.Key.Day}: {string.Join(" + ", g.Select(p => p.Requirement.Item.Name).Distinct())}"));

        // First placement per cell (H3 above already reports any clash).
        var cell = bySectionSlot.ToDictionary(g => g.Key, g => g.First().Requirement);
        Check("L2", "No subject spans a break", grid.Days.SelectMany(d => grid.BreakAfter[d].SelectMany(p =>
        {
            var next = grid.Periods[d].SkipWhile(x => x != p).Skip(1).FirstOrDefault();
            return input.SchedulableSections
                .Where(s => next > 0 && cell.TryGetValue((s.Id, d, p), out var a) && cell.TryGetValue((s.Id, d, next), out var b) && a.Index == b.Index)
                .Select(s => $"{s.DisplayName} {d} P{p}-P{next}");
        })));

        Check("L3", "Max 3 consecutive periods of one subject", input.SchedulableSections.SelectMany(s => grid.Days.SelectMany(d => grid.Runs(d).SelectMany(run =>
        {
            var hits = new List<string>();
            var streak = 0; int? last = null;
            foreach (var p in run)
            {
                var k = cell.TryGetValue((s.Id, d, p), out var r) ? r.Index : (int?)null;
                streak = k is not null && k == last ? streak + 1 : 1;
                last = k;
                if (k is not null && streak > L3MaxConsecutiveRule.MaxRun) hits.Add($"{s.DisplayName} {d} P{p}");
            }
            return hits;
        }))));

        Check("B4", "Same-first-word singles not paired", input.SchedulableSections.SelectMany(s => grid.Days.SelectMany(d => grid.Pairs[d]
            .Where(pair => cell.TryGetValue((s.Id, d, pair.First), out var a) && cell.TryGetValue((s.Id, d, pair.Second), out var b)
                           && a.Index != b.Index && !a.Item.IsBlock && !b.Item.IsBlock && TextUtil.FirstWord(a.Item.Name) == TextUtil.FirstWord(b.Item.Name))
            .Select(pair => $"{s.DisplayName} {d} P{pair.First}-{pair.Second}"))));

        // ── Soft penalties, recomputed independently ──
        var soft = new List<SoftViolation>();
        int W(string idOrCode, int fallback) => ds.Rules.FirstOrDefault(r => r.Tier == "soft" && (r.Id == idOrCode || r.Code == idOrCode))?.PenaltyWeight ?? fallback;

        if (options.SoftConstraints)
        {
            var mathLate = placements.Count(p => TextUtil.FirstWord(p.Requirement.Item.Name) == "mathematics" && !grid.Morning[p.Day].Contains(p.Period));
            soft.Add(Soft("PR-MATH", "Mathematics periods after lunch", mathLate, W("PR-MATH", 10)));

            int Over(Func<LessonRequirement, bool> pick) => placements.Where(p => pick(p.Requirement))
                .GroupBy(p => (p.Requirement.Section.Id, p.Day)).Sum(g => Math.Max(0, g.Count() - 1));
            soft.Add(Soft("DB-GL-DAILY", "Games periods beyond one per day", Over(ModelContext.IsGames), W("max_one_games_per_day", 8)));
            soft.Add(Soft("DB-GL-DAILY", "Library periods beyond one per day", Over(ModelContext.IsLibrary), W("max_one_games_per_day", 8)));

            var runs = input.SchedulableSections.Sum(s => grid.Days.Sum(d => grid.Runs(d).Sum(run =>
                Enumerable.Range(0, Math.Max(0, run.Count - 2)).Count(i => run.Skip(i).Take(3).All(p => cell.TryGetValue((s.Id, d, p), out var r) && ModelContext.IsGames(r))))));
            soft.Add(Soft("DB-GAMES-RUN", "Windows of 3 consecutive Games periods", runs, W("max_two_consecutive_games", 8)));
        }
        if (!options.StrictBlocks)
            soft.Add(Soft("H5-SPLIT", "Block subjects split into singles (force-fill parity)", splitCount, options.SplitBlockPenalty));

        return new ValidationReport
        {
            HardConstraintsSatisfied = checks.All(c => c.Passed),
            HardRuleChecks = checks,
            SoftConstraintPenalty = soft.Sum(s => s.Penalty),
            ViolatedSoftConstraints = soft.Where(s => s.Count > 0).ToList()
        };
    }

    private static SoftViolation Soft(string id, string description, int count, int weight) =>
        new() { RuleId = id, Description = description, Count = count, Weight = weight, Penalty = count * weight };

    private static bool MergedMember(SchoolDataset ds, LessonRequirement r) =>
        ds.Overrides.MergedSections.Any(m => TextUtil.SameName(m.Subject, r.Item.Name)
            && m.SectionIds.Skip(1).Contains(r.Section.Id, StringComparer.OrdinalIgnoreCase));
}
