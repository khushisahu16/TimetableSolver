using Timetable.Core.Domain;

namespace Timetable.Core.Constraints;

/// <summary>
/// The weekly teaching grid derived from bell-schedule.json.
///  • Only teaching periods become slots — break periods never get variables (H4).
///  • A "break boundary" sits between period p and p+1 when a break starts at p's end (or the times are not contiguous).
///  • Slot-pairs follow production rule B2: consecutive non-break slots, paired left-to-right without overlap.
///    Mon–Thu: (1,2) (3,4) (5,6) (7,8)    Fri–Sat: (1,2) (3,4) (5,6) (7,8) (9,10)   → 26 pairs = 52 slots.
/// </summary>
public sealed class SlotGrid
{
    public IReadOnlyList<WeekDay> Days { get; }
    public IReadOnlyDictionary<WeekDay, IReadOnlyList<int>> Periods { get; }
    public IReadOnlyDictionary<WeekDay, IReadOnlySet<int>> BreakAfter { get; }
    public IReadOnlyDictionary<WeekDay, IReadOnlyList<(int First, int Second)>> Pairs { get; }
    public IReadOnlyDictionary<WeekDay, IReadOnlySet<int>> Morning { get; }
    public IReadOnlyDictionary<WeekDay, DayProfile> Profiles { get; }

    public int TotalSlots => Periods.Values.Sum(p => p.Count);
    public int TotalPairs => Pairs.Values.Sum(p => p.Count);

    public SlotGrid(BellSchedule bell)
    {
        Days = bell.WorkingDays;
        Profiles = bell.Profiles;
        var periods = new Dictionary<WeekDay, IReadOnlyList<int>>();
        var breaks = new Dictionary<WeekDay, IReadOnlySet<int>>();
        var pairs = new Dictionary<WeekDay, IReadOnlyList<(int, int)>>();
        var morning = new Dictionary<WeekDay, IReadOnlySet<int>>();

        foreach (var day in Days)
        {
            var profile = bell.Profiles[day];
            var tp = profile.TeachingPeriods;
            periods[day] = tp.Select(t => t.Period).ToList();

            var after = new HashSet<int>();
            for (var i = 0; i < tp.Count - 1; i++)
            {
                var gap = tp[i].End != tp[i + 1].Start;
                var breakStarts = profile.Breaks.Any(b => b.Start == tp[i].End);
                if (gap || breakStarts) after.Add(tp[i].Period);
            }
            breaks[day] = after;

            var list = new List<(int, int)>();
            for (var i = 0; i < tp.Count - 1;)
            {
                if (!after.Contains(tp[i].Period)) { list.Add((tp[i].Period, tp[i + 1].Period)); i += 2; }
                else i += 1;
            }
            pairs[day] = list;
            morning[day] = profile.MorningPeriods.ToHashSet();
        }

        Periods = periods;
        BreakAfter = breaks;
        Pairs = pairs;
        Morning = morning;
    }

    public IEnumerable<(WeekDay Day, int Period)> AllSlots() =>
        Days.SelectMany(d => Periods[d].Select(p => (d, p)));

    /// <summary>The first slot-pair of a day (G1: Games/Library never here).</summary>
    public IReadOnlyList<int> FirstPair(WeekDay day) => Pairs[day].Count > 0 ? [Pairs[day][0].First, Pairs[day][0].Second] : [];

    /// <summary>Maximal runs of consecutive periods not interrupted by a break (used by L3).</summary>
    public IEnumerable<IReadOnlyList<int>> Runs(WeekDay day)
    {
        var run = new List<int>();
        foreach (var p in Periods[day])
        {
            run.Add(p);
            if (BreakAfter[day].Contains(p)) { yield return run; run = []; }
        }
        if (run.Count > 0) yield return run;
    }

    public TeachingPeriod Info(WeekDay day, int period) => Profiles[day].TeachingPeriods.First(t => t.Period == period);
}
