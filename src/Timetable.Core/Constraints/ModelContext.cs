using Google.OrTools.Sat;
using Timetable.Core.Data;
using Timetable.Core.Domain;

namespace Timetable.Core.Constraints;

/// <summary>
/// CP-SAT decision variables for one generation run, plus helpers shared by the constraint rules.
///
/// Variables (k = lesson requirement = one curriculum item of one section):
///   Single[k,d,p] ∈ {0,1}  — k occupies period p of day d as a single period.
///   Block[k,d,j]  ∈ {0,1}  — k occupies BOTH periods of slot-pair j of day d (only for block subjects, periodsPerDay ≥ 2).
///   Extra[k]      ∈ ℕ      — number of additional block splits (0 in StrictBlocks mode).
/// Derived:
///   X[k,d,p] = Single[k,d,p] + Block[k,d,pair(p)]   (0/1 "k is taught at d,p")
///   DayUsed[k,d] ⇔ Σ_p X[k,d,p] ≥ 1
/// Break periods never receive variables (H4).
/// </summary>
public sealed class ModelContext
{
    public CpModel Model { get; } = new();
    public SlotGrid Grid { get; }
    public IReadOnlyList<LessonRequirement> Requirements { get; }
    public SchoolDataset Dataset { get; }
    public TimetableOptions Options { get; }
    public IReadOnlySet<string> DisabledRules { get; }

    private readonly Dictionary<(int K, WeekDay D, int P), BoolVar> _single = [];
    private readonly Dictionary<(int K, WeekDay D, int J), BoolVar> _block = [];
    private readonly Dictionary<(int K, WeekDay D), BoolVar> _dayUsed = [];
    private readonly Dictionary<int, IntVar> _extra = [];
    private readonly Dictionary<string, int> _constraintCounts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Soft-constraint terms: (rule id, description, weight, penalty expression).</summary>
    public List<(string RuleId, string Description, int Weight, LinearExpr Term)> Penalties { get; } = [];

    public IReadOnlyDictionary<string, int> ConstraintCounts => _constraintCounts;

    public ModelContext(SchoolDataset dataset, IReadOnlyList<LessonRequirement> requirements, TimetableOptions options, IReadOnlySet<string> disabledRules)
    {
        Dataset = dataset;
        Requirements = requirements;
        Options = options;
        DisabledRules = disabledRules;
        Grid = new SlotGrid(dataset.Bell);
        CreateVariables();
    }

    private void CreateVariables()
    {
        foreach (var r in Requirements)
        {
            var k = r.Index;
            foreach (var d in Grid.Days)
            {
                foreach (var p in Grid.Periods[d])
                    _single[(k, d, p)] = Model.NewBoolVar($"s_{k}_{(int)d}_{p}");

                if (!r.Item.IsBlock) continue;
                for (var j = 0; j < Grid.Pairs[d].Count; j++)
                    _block[(k, d, j)] = Model.NewBoolVar($"b_{k}_{(int)d}_{j}");
            }
            if (r.Item.IsBlock)
                _extra[k] = Model.NewIntVar(0, Options.StrictBlocks ? 0 : r.Item.PeriodsPerWeek / 2, $"extra_{k}");
        }
    }

    public bool IsEnabled(string ruleId) => !DisabledRules.Contains(ruleId);

    public BoolVar Single(int k, WeekDay d, int p) => _single[(k, d, p)];

    public BoolVar? Block(int k, WeekDay d, int pairIndex) => _block.TryGetValue((k, d, pairIndex), out var b) ? b : null;

    public IntVar? Extra(int k) => _extra.TryGetValue(k, out var e) ? e : null;

    public int PairIndexOf(WeekDay d, int period)
    {
        var pairs = Grid.Pairs[d];
        for (var j = 0; j < pairs.Count; j++)
            if (pairs[j].First == period || pairs[j].Second == period) return j;
        return -1;
    }

    /// <summary>X[k,d,p]: 1 when requirement k is taught at (d,p).</summary>
    public LinearExpr X(int k, WeekDay d, int p)
    {
        var j = PairIndexOf(d, p);
        var block = j >= 0 ? Block(k, d, j) : null;
        return block is null ? Single(k, d, p) : Sum([Single(k, d, p), block]);
    }

    /// <summary>Number of periods of k on day d.</summary>
    public LinearExpr DayCount(int k, WeekDay d) => Sum(Grid.Periods[d].Select(p => X(k, d, p)));

    public LinearExpr WeekCount(int k) => Sum(Grid.Days.Select(d => DayCount(k, d)));

    /// <summary>DayUsed[k,d] ⇔ k appears at least once on day d (channelled both ways).</summary>
    public BoolVar DayUsed(int k, WeekDay d)
    {
        if (_dayUsed.TryGetValue((k, d), out var u)) return u;
        u = Model.NewBoolVar($"u_{k}_{(int)d}");
        var count = DayCount(k, d);
        Model.Add(count >= 1).OnlyEnforceIf(u);
        Model.Add(count == 0).OnlyEnforceIf(u.Not());
        _dayUsed[(k, d)] = u;
        return u;
    }

    /// <summary>Forbid requirement k at (d,p) — fixes the single and the covering block variable to 0.</summary>
    public void Forbid(string ruleId, int k, WeekDay d, int p)
    {
        Add(ruleId, Single(k, d, p) == 0);
        var j = PairIndexOf(d, p);
        if (j >= 0 && Block(k, d, j) is { } b) Add(ruleId, b == 0);
    }

    public Constraint Add(string ruleId, BoundedLinearExpression expression)
    {
        _constraintCounts[ruleId] = _constraintCounts.GetValueOrDefault(ruleId) + 1;
        return Model.Add(expression);
    }

    public void AddPenalty(string ruleId, string description, int weight, LinearExpr term) =>
        Penalties.Add((ruleId, description, weight, term));

    public IEnumerable<IGrouping<string, LessonRequirement>> BySection() => Requirements.GroupBy(r => r.Section.Id);

    /// <summary>Builds Σ terms without ambiguous LinearExpr.Sum overloads (BoolVar is both LinearExpr and ILiteral).</summary>
    public static LinearExpr Sum(IEnumerable<LinearExpr> terms)
    {
        var builder = LinearExpr.NewBuilder();
        foreach (var t in terms) builder.Add(t);
        return builder;
    }

    private static readonly char[] NameSeparators = [' ', '/'];

    public static bool IsGames(LessonRequirement r) => TextUtil.Normalize(r.Item.Name).Split(NameSeparators, StringSplitOptions.RemoveEmptyEntries).Contains("games");

    public static bool IsLibrary(LessonRequirement r) => TextUtil.Normalize(r.Item.Name).Split(NameSeparators, StringSplitOptions.RemoveEmptyEntries).Contains("library");
}
