using System.Globalization;
using System.Text.Json;
using Timetable.Core.Domain;

namespace Timetable.Core.Data;

/// <summary>Loads sections.json, bell-schedule.json, scheduling-rules.json, subject-aliases.json and overrides.json.</summary>
public static class JsonLoaders
{
    private static JsonDocument Open(string path) =>
        JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

    public static IReadOnlyList<Section> LoadSections(string path)
    {
        using var doc = Open(path);
        var list = new List<Section>();
        foreach (var s in doc.RootElement.GetProperty("sections").EnumerateArray())
        {
            list.Add(new Section(
                Id: s.GetProperty("id").GetString()!,
                DisplayName: s.GetProperty("displayName").GetString()!,
                Grade: s.GetProperty("grade").GetString()!,
                SectionName: s.GetProperty("section").GetString()!,
                CurriculumKey: s.GetProperty("curriculumKey").GetString()!,
                Capacity: s.TryGetProperty("capacity", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 0));
        }

        var dupes = list.GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dupes.Count > 0) throw new InvalidDataException($"Duplicate section ids in sections.json: {string.Join(", ", dupes)}");
        return list;
    }

    public static BellSchedule LoadBellSchedule(string path)
    {
        using var doc = Open(path);
        var root = doc.RootElement;
        var days = root.GetProperty("workingDays").EnumerateArray().Select(d => ParseDay(d.GetString()!)).ToList();

        DayProfile ReadProfile(string name)
        {
            var p = root.GetProperty(name);
            var teaching = p.GetProperty("teachingPeriods").EnumerateArray()
                .Select(t => new TeachingPeriod(
                    t.GetProperty("period").GetInt32(),
                    t.GetProperty("slot").GetString()!,
                    ParseTime(t.GetProperty("start").GetString()!),
                    ParseTime(t.GetProperty("end").GetString()!)))
                .OrderBy(t => t.Period)
                .ToList();
            var breaks = p.TryGetProperty("breakPeriods", out var b)
                ? b.EnumerateArray().Select(x => new BreakPeriod(
                    x.GetProperty("slot").GetString()!,
                    ParseTime(x.GetProperty("start").GetString()!),
                    ParseTime(x.GetProperty("end").GetString()!))).ToList()
                : [];
            var morning = p.TryGetProperty("morningPeriods", out var m)
                ? m.EnumerateArray().Select(x => x.GetInt32()).ToList()
                : MorningFromLunch(teaching, breaks);
            return new DayProfile(name, teaching, breaks, morning);
        }

        var monThu = ReadProfile("mondayToThursday");
        var friSat = ReadProfile("fridayAndSaturday");
        var profiles = days.ToDictionary(d => d, d => d <= WeekDay.THURSDAY ? monThu : friSat);
        var capacity = root.TryGetProperty("weeklyTeachingCapacity", out var cap)
            ? cap.GetInt32()
            : profiles.Values.Sum(p => p.TeachingPeriods.Count);

        var computed = profiles.Values.Sum(p => p.TeachingPeriods.Count);
        if (computed != capacity)
            throw new InvalidDataException($"bell-schedule.json: weeklyTeachingCapacity={capacity} but teaching periods sum to {computed}.");

        return new BellSchedule(root.TryGetProperty("scheduleName", out var n) ? n.GetString()! : "Schedule", days, profiles, capacity);
    }

    private static List<int> MorningFromLunch(List<TeachingPeriod> teaching, List<BreakPeriod> breaks)
    {
        var lunch = breaks.FirstOrDefault(b => b.Slot.Contains("lunch", StringComparison.OrdinalIgnoreCase));
        return lunch is null ? teaching.Take(4).Select(t => t.Period).ToList()
                             : teaching.Where(t => t.End <= lunch.Start).Select(t => t.Period).ToList();
    }

    public static IReadOnlyList<RuleDefinition> LoadRules(string path)
    {
        using var doc = Open(path);
        var list = new List<RuleDefinition>();
        foreach (var tier in new[] { "mandatoryHard", "blockAndLayout", "soft", "optional", "deferred" })
        {
            if (!doc.RootElement.TryGetProperty(tier, out var arr)) continue;
            foreach (var r in arr.EnumerateArray())
            {
                list.Add(new RuleDefinition(
                    Id: Str(r, "id") ?? "?",
                    EngineRuleId: Str(r, "engineRuleId") ?? Str(r, "id") ?? "?",
                    Code: Str(r, "code") ?? "",
                    Tier: tier,
                    Description: Str(r, "description") ?? "",
                    PenaltyWeight: r.TryGetProperty("penaltyWeight", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : null));
            }
        }
        return list;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> LoadAliases(string path)
    {
        if (!File.Exists(path)) return new Dictionary<string, IReadOnlyList<string>>();
        using var doc = Open(path);
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in doc.RootElement.GetProperty("aliases").EnumerateObject())
            result[p.Name] = p.Value.EnumerateArray().Select(v => v.GetString()!).ToList();
        return result;
    }

    public static SchedulingOverrides LoadOverrides(string path)
    {
        if (!File.Exists(path)) return SchedulingOverrides.Empty;
        using var doc = Open(path);
        var root = doc.RootElement;

        IEnumerable<JsonElement> Arr(string name) =>
            root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

        static List<SlotRef> Slots(JsonElement e, string name) =>
            e.TryGetProperty(name, out var s)
                ? s.EnumerateArray().Select(x => new SlotRef(ParseDay(x.GetProperty("day").GetString()!), x.GetProperty("period").GetInt32())).ToList()
                : [];

        static List<WeekDay> Days(JsonElement e, string name) =>
            e.TryGetProperty(name, out var s) ? s.EnumerateArray().Select(x => ParseDay(x.GetString()!)).ToList() : [];

        return new SchedulingOverrides(
            Arr("teacherAvailability").Select(e => new TeacherAvailability(Str(e, "teacherCode")!, Days(e, "offDays"), Slots(e, "unavailableSlots"))).ToList(),
            Arr("dayRestrictions").Select(e => new DayRestriction(Str(e, "curriculumKey")!, Str(e, "subject")!, Days(e, "days"))).ToList(),
            Arr("fixedSlots").Select(e => new FixedSlotRule(Str(e, "curriculumKey")!, Str(e, "subject")!, Slots(e, "slots"))).ToList(),
            Arr("mergedSections").Select(e => new MergeRule(
                Str(e, "curriculumKey")!, Str(e, "subject")!,
                e.GetProperty("sectionIds").EnumerateArray().Select(x => x.GetString()!).ToList())).ToList());
    }

    public static WeekDay ParseDay(string value) =>
        Enum.TryParse<WeekDay>(value.Trim(), ignoreCase: true, out var d)
            ? d
            : throw new InvalidDataException($"Unknown day '{value}'. Expected MONDAY … SATURDAY.");

    private static TimeOnly ParseTime(string value) => TimeOnly.ParseExact(value.Trim(), "HH:mm", CultureInfo.InvariantCulture);

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
