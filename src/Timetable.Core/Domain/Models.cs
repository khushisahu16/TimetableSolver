namespace Timetable.Core.Domain;

/// <summary>Working days in bell-schedule order (Monday = 1 … Saturday = 6).</summary>
public enum WeekDay
{
    MONDAY = 1,
    TUESDAY = 2,
    WEDNESDAY = 3,
    THURSDAY = 4,
    FRIDAY = 5,
    SATURDAY = 6
}

public enum CurriculumItemType
{
    Subject,
    ActivityGroup
}

/// <summary>One class section from sections.json (e.g. "Grade 10 - Lily").</summary>
public sealed record Section(
    string Id,
    string DisplayName,
    string Grade,
    string SectionName,
    string CurriculumKey,
    int Capacity)
{
    public static readonly string[] PrePrimaryKeys = ["Pre Nursery", "Nursery", "Junior KG", "Senior KG"];

    public bool IsPrePrimary => PrePrimaryKeys.Contains(CurriculumKey, StringComparer.OrdinalIgnoreCase);

    /// <summary>Class number used for sort order (P5). Pre-primary sorts first.</summary>
    public int ClassNumber =>
        int.TryParse(CurriculumKey.Replace("Class", "", StringComparison.OrdinalIgnoreCase).Trim(), out var n) ? n : 0;
}

/// <summary>One subject / activity requirement for a grade (CLASS_WISE_SUBJECTS.md).</summary>
public sealed record CurriculumItem(
    string CurriculumKey,
    string Name,
    CurriculumItemType Type,
    int PeriodsPerDay,
    int PeriodsPerWeek)
{
    /// <summary>Production engine: periodsPerDay ≥ 2 ⇒ block subject (A1/B1/H5).</summary>
    public bool IsBlock => PeriodsPerDay >= 2;

    public bool IsActivity => Type == CurriculumItemType.ActivityGroup;

    /// <summary>Activity groups list their options separated by "/" (e.g. "Games / Library").</summary>
    public IReadOnlyList<string> Options =>
        Name.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>A formal teaching_assignments row (class or section level).</summary>
public sealed record AssignmentRow(
    string TeacherCode,
    string TeacherName,
    string CurriculumKey,
    string? SectionId,
    string AssignmentType,
    string Subject,
    int WorkloadPerWeek,
    string Source)
{
    public bool IsPlaceholder => TeacherCode.Equals(Teacher.PlaceholderCode, StringComparison.OrdinalIgnoreCase);
    public bool IsZeroWorkload => !IsPlaceholder && WorkloadPerWeek <= 0;
}

public sealed record Teacher(string Code, string Name)
{
    public const string PlaceholderCode = "UNASSIGNED-TT";
}

public sealed record TeachingPeriod(int Period, string Slot, TimeOnly Start, TimeOnly End);

public sealed record BreakPeriod(string Slot, TimeOnly Start, TimeOnly End);

/// <summary>Bell profile for one day (Mon–Thu or Fri–Sat).</summary>
public sealed record DayProfile(
    string Name,
    IReadOnlyList<TeachingPeriod> TeachingPeriods,
    IReadOnlyList<BreakPeriod> Breaks,
    IReadOnlyList<int> MorningPeriods);

public sealed record BellSchedule(
    string Name,
    IReadOnlyList<WeekDay> WorkingDays,
    IReadOnlyDictionary<WeekDay, DayProfile> Profiles,
    int WeeklyTeachingCapacity);

public sealed record SlotRef(WeekDay Day, int Period);

public sealed record TeacherAvailability(string TeacherCode, IReadOnlyList<WeekDay> OffDays, IReadOnlyList<SlotRef> UnavailableSlots);

public sealed record DayRestriction(string CurriculumKey, string Subject, IReadOnlyList<WeekDay> Days);

public sealed record FixedSlotRule(string CurriculumKey, string Subject, IReadOnlyList<SlotRef> Slots);

public sealed record MergeRule(string CurriculumKey, string Subject, IReadOnlyList<string> SectionIds);

public sealed record SchedulingOverrides(
    IReadOnlyList<TeacherAvailability> TeacherAvailability,
    IReadOnlyList<DayRestriction> DayRestrictions,
    IReadOnlyList<FixedSlotRule> FixedSlots,
    IReadOnlyList<MergeRule> MergedSections)
{
    public static SchedulingOverrides Empty { get; } = new([], [], [], []);
}

/// <summary>A rule entry from scheduling-rules.json (used for ids, descriptions and penalty weights).</summary>
public sealed record RuleDefinition(string Id, string EngineRuleId, string Code, string Tier, string Description, int? PenaltyWeight);

/// <summary>Everything the loader produced from the dataset files, before teacher resolution.</summary>
public sealed class SchoolDataset
{
    public required string DataDirectory { get; init; }
    public required IReadOnlyList<Section> Sections { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyList<CurriculumItem>> Curriculum { get; init; }
    public required IReadOnlyList<AssignmentRow> Assignments { get; init; }
    public required IReadOnlyDictionary<string, Teacher> Teachers { get; init; }
    public required BellSchedule Bell { get; init; }
    public required IReadOnlyList<RuleDefinition> Rules { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyList<string>> SubjectAliases { get; init; }
    public required SchedulingOverrides Overrides { get; init; }

    /// <summary>"Excel" when TEACHER_CLASS_ALLOCATION.xlsx was found, otherwise "Markdown".</summary>
    public required string AssignmentSource { get; init; }

    public required IReadOnlyList<string> LoadWarnings { get; init; }

    /// <summary>Teaching staff listed in the roster without any assignment.</summary>
    public required IReadOnlyList<Teacher> TeachersWithoutAssignments { get; init; }
}

/// <summary>
/// A schedulable unit for the solver: one curriculum item for one section, with a resolved teacher
/// (null for activity groups, which are not teacher-booked per T6/AC8).
/// </summary>
public sealed record LessonRequirement(
    int Index,
    Section Section,
    CurriculumItem Item,
    Teacher? Teacher,
    string TeacherResolution,
    IReadOnlyList<string> ActivityInstructors)
{
    public bool IsTeacherBooked => Teacher is not null && !Item.IsActivity;
    public string Key => $"{Section.Id}|{Item.Name}";
}
