using Timetable.Core.Constraints;
using Timetable.Core.Data;
using Timetable.Core.Domain;

namespace Timetable.Core.Solver;

public sealed record Finding(bool Blocking, string RuleId, string Message);

/// <summary>
/// Cheap arithmetic checks run before CP-SAT. Blocking findings are necessary-condition violations: when one exists the
/// model is provably infeasible, and the finding is the human-readable explanation returned in schedulingConflicts (AC-7).
/// </summary>
public static class PreSolveAnalyzer
{
    public static IReadOnlyList<Finding> Analyze(ResolvedInput input, TimetableOptions options)
    {
        var findings = new List<Finding>();
        var grid = new SlotGrid(input.Dataset.Bell);
        var days = grid.Days.Count;

        // Teacher capacity (H1 + H2): weekly demand vs available slots.
        foreach (var t in input.Requirements.Where(r => r.IsTeacherBooked).GroupBy(r => r.Teacher!.Code))
        {
            var demand = t.Sum(r => r.Item.PeriodsPerWeek);
            var availability = input.Dataset.Overrides.TeacherAvailability.FirstOrDefault(a => a.TeacherCode.Equals(t.Key, StringComparison.OrdinalIgnoreCase));
            var capacity = grid.AllSlots().Count(s =>
                availability is null || (!availability.OffDays.Contains(s.Day) && !availability.UnavailableSlots.Contains(new SlotRef(s.Day, s.Period))));
            var sections = t.Select(r => r.Section).Distinct().ToList();
            var name = t.First().Teacher!.Name;

            if (demand > capacity)
                findings.Add(new Finding(true, "H1",
                    $"Teacher {t.Key} ({name}): {demand} periods required across {DescribeSections(sections)} but max capacity is {capacity}."));
            else if (demand >= capacity - 2 && sections.Count > 1)
                findings.Add(new Finding(false, "H1",
                    $"Teacher {t.Key} ({name}) is loaded to {demand}/{capacity} periods across {sections.Count} sections — tightest shared teacher."));
        }

        foreach (var section in input.Requirements.GroupBy(r => r.Section.Id))
        {
            var s = section.First().Section;
            var demand = section.Sum(r => r.Item.PeriodsPerWeek);

            if (demand > grid.TotalSlots)
                findings.Add(new Finding(true, "H3", $"{s.DisplayName}: {demand} periods demanded but only {grid.TotalSlots} teaching slots exist."));

            // H7: each item needs ceil(ppw/ppd) distinct days.
            foreach (var r in section.Where(r => MinDays(r) > days))
                findings.Add(new Finding(true, "H7",
                    $"{s.DisplayName}: {r.Item.Name} needs {r.Item.PeriodsPerWeek} periods at max {r.Item.PeriodsPerDay}/day = {MinDays(r)} days, but the week has {days}."));

            // L1: same-first-word items need pairwise different days.
            foreach (var g in section.GroupBy(r => TextUtil.FirstWord(r.Item.Name)).Where(g => g.Count() > 1))
            {
                var need = g.Sum(MinDays);
                if (need > days)
                    findings.Add(new Finding(true, "L1",
                        $"{s.DisplayName}: {string.Join(" + ", g.Select(r => $"{r.Item.Name} ({r.Item.PeriodsPerWeek} ppw, max {r.Item.PeriodsPerDay}/day → ≥{MinDays(r)} days)"))} " +
                        $"must be on different days (L1) = {need} days, but the week has {days}."));
            }

            // H5 parity: when the section is completely schedulable every pair holds a block or two DIFFERENT singles.
            if (demand == grid.TotalSlots && grid.TotalSlots == grid.TotalPairs * 2)
            {
                var singles = section.Select(r => (r, n: r.Item.IsBlock ? r.Item.PeriodsPerWeek % 2 : r.Item.PeriodsPerWeek)).Where(x => x.n > 0).ToList();
                var total = singles.Sum(x => x.n);
                var largest = singles.OrderByDescending(x => x.n).FirstOrDefault();
                var odd = total % 2 == 1;
                var unpairable = largest.r is not null && largest.n > total - largest.n;
                if (odd || unpairable)
                {
                    var minSplits = odd ? 1 : (int)Math.Ceiling((largest.n - (total - largest.n)) / 2.0);
                    var text = $"{s.DisplayName}: every slot-pair must hold one block or two different single-period subjects, but the only singles are " +
                               $"{string.Join(", ", singles.Select(x => $"{x.r.Item.Name} ×{x.n}"))} — at least {minSplits} block subject(s) must be split into singles.";
                    findings.Add(options.StrictBlocks
                        ? new Finding(true, "H5", text + " StrictBlocks is on, so this section is infeasible.")
                        : new Finding(false, "H5", text + " Allowed as a penalised force-fill split (H5-SPLIT)."));
                }
            }
        }

        return findings;
    }

    private static int MinDays(LessonRequirement r) => (int)Math.Ceiling(r.Item.PeriodsPerWeek / (double)Math.Max(1, r.Item.PeriodsPerDay));

    private static string DescribeSections(List<Section> sections) =>
        sections.Count <= 4
            ? string.Join(", ", sections.Select(s => s.DisplayName))
            : $"{sections.Count} sections ({string.Join(", ", sections.Select(s => $"Grade {s.Grade}").Distinct())})";
}
