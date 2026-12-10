using System.Text.Json.Serialization;

namespace Timetable.Core.Reporting;

/// <summary>Data-quality problem found while loading / resolving the dataset (never silently skipped).</summary>
public sealed record DataConflict
{
    public required string Type { get; init; }
    public string Severity { get; init; } = ConflictSeverity.Error;
    public string? Section { get; init; }
    public string? SectionId { get; init; }
    public string? Subject { get; init; }
    public string? TeacherCode { get; init; }
    public string? RuleId { get; init; }
    public required string Message { get; init; }
}

public static class ConflictSeverity
{
    /// <summary>Lesson demand that cannot be scheduled.</summary>
    public const string Error = "error";
    /// <summary>Scheduled, but on an assumption the school should confirm.</summary>
    public const string Warning = "warning";
    public const string Info = "info";
}

public static class ConflictTypes
{
    public const string UnassignedTeacher = "UNASSIGNED_TEACHER";
    public const string UnassignedTeacherCovered = "UNASSIGNED_TEACHER_COVERED";
    public const string ZeroWorkload = "ZERO_WORKLOAD";
    public const string NoTeacherAssignment = "NO_TEACHER_ASSIGNMENT";
    public const string AliasTeacherMatch = "ALIAS_TEACHER_MATCH";
    public const string AssignmentNotInCurriculum = "ASSIGNMENT_NOT_IN_CURRICULUM";
    public const string AssignmentUnused = "ASSIGNMENT_UNUSED";
    public const string ExcludedPrePrimary = "EXCLUDED_PRE_PRIMARY";
    public const string MissingCurriculum = "MISSING_CURRICULUM";
    public const string CurriculumTotalMismatch = "CURRICULUM_TOTAL_MISMATCH";
    public const string WorkloadMismatch = "WORKLOAD_MISMATCH";
    public const string AssumptionTeacherAvailability = "ASSUMPTION_TEACHER_AVAILABILITY";
    public const string AssumptionRooms = "ASSUMPTION_ROOMS";
    public const string MergeTeacherMismatch = "MERGE_TEACHER_MISMATCH";
    public const string InvalidOverride = "INVALID_OVERRIDE";
}

public sealed class TimetableResult
{
    public bool Success { get; set; }
    public string? RunId { get; set; }
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.UtcNow;
    public SolverInfo Solver { get; set; } = new();
    public RunSummary Summary { get; set; } = new();
    public List<DataConflict> DataConflicts { get; set; } = [];
    public List<string> SchedulingConflicts { get; set; } = [];
    public Dictionary<string, Dictionary<string, List<SectionLesson>>> SectionTimetables { get; set; } = [];
    public Dictionary<string, Dictionary<string, List<TeacherLesson>>> TeacherTimetables { get; set; } = [];
    public List<SectionSummary> Sections { get; set; } = [];
    public List<TeacherSummary> Teachers { get; set; } = [];
    public ValidationReport Validation { get; set; } = new();
    public List<string> Assumptions { get; set; } = [];
}

public sealed class SolverInfo
{
    public string Engine { get; set; } = "Google OR-Tools CP-SAT";
    public string Status { get; set; } = "NOT_RUN";

    /// <summary>"CP-SAT" or "pre-solve analysis" (necessary-condition proof of infeasibility, search skipped).</summary>
    public string ProvenBy { get; set; } = "CP-SAT";
    public long WallTimeMs { get; set; }
    public int TimeLimitSeconds { get; set; }
    public double? ObjectiveValue { get; set; }
    public double? BestObjectiveBound { get; set; }
    public int Workers { get; set; }
    public int Variables { get; set; }
    public int Constraints { get; set; }

    /// <summary>CP-SAT constraints added per rule id (hard rules only) — shows how the model is composed.</summary>
    public Dictionary<string, int> ConstraintsByRule { get; set; } = [];

    public RunOptionsEcho Options { get; set; } = new();
}

public sealed class RunOptionsEcho
{
    public bool StrictBlocks { get; set; }
    public bool AliasOverridesPlaceholder { get; set; }
    public string ZeroWorkloadPolicy { get; set; } = "Reconcile";
    public bool IncludePrePrimary { get; set; }
    public bool SoftConstraints { get; set; }
    public int RandomSeed { get; set; }
}

public sealed class RunSummary
{
    public int SectionsTotal { get; set; }
    public int SectionsScheduled { get; set; }
    public int SectionsFullyScheduled { get; set; }
    public int SectionsExcluded { get; set; }
    public int TotalSlotsCapacity { get; set; }
    public int TotalSlotsDemanded { get; set; }
    public int TotalSlotsSchedulable { get; set; }
    public int TotalSlotsScheduled { get; set; }
    public int TotalSlotsUnfilled { get; set; }
    public int TeachersInvolved { get; set; }
    public int AssignmentRowsLoaded { get; set; }
    public string AssignmentSource { get; set; } = "";
    public int UnassignedPlaceholderRows { get; set; }
    public int UnassignedSectionSubjects { get; set; }
    public int ZeroWorkloadRows { get; set; }
    public int SplitBlocks { get; set; }
}

public sealed record SectionLesson
{
    public int Period { get; init; }
    public string Slot { get; init; } = "";
    public string Start { get; init; } = "";
    public string End { get; init; } = "";
    public string Subject { get; init; } = "";
    public string? TeacherCode { get; init; }
    public string? TeacherName { get; init; }
    public bool IsActivity { get; init; }

    /// <summary>"BLOCK" (two consecutive periods), "SINGLE", or "FREE" (no schedulable demand left).</summary>
    public string Kind { get; init; } = "SINGLE";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; init; }
}

public sealed record TeacherLesson
{
    public int Period { get; init; }
    public string Slot { get; init; } = "";
    public string Section { get; init; } = "";
    public string SectionId { get; init; } = "";
    public string Subject { get; init; } = "";
}

public sealed class SectionSummary
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Grade { get; set; } = "";
    public string CurriculumKey { get; set; } = "";
    public bool Excluded { get; set; }
    public int Capacity { get; set; }
    public int Demanded { get; set; }
    public int Schedulable { get; set; }
    public int Scheduled { get; set; }
    public List<string> UnfilledSubjects { get; set; } = [];
}

public sealed class TeacherSummary
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int PeriodsPerWeek { get; set; }
    public int SectionsTaught { get; set; }
    public List<string> Subjects { get; set; } = [];
}

public sealed class ValidationReport
{
    public bool HardConstraintsSatisfied { get; set; }
    public int SoftConstraintPenalty { get; set; }
    public List<RuleCheck> HardRuleChecks { get; set; } = [];
    public List<SoftViolation> ViolatedSoftConstraints { get; set; } = [];
}

public sealed class RuleCheck
{
    public string RuleId { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Passed { get; set; }
    public int Violations { get; set; }
    public List<string> Samples { get; set; } = [];
}

public sealed class SoftViolation
{
    public string RuleId { get; set; } = "";
    public string Description { get; set; } = "";
    public int Count { get; set; }
    public int Weight { get; set; }
    public int Penalty { get; set; }
}

/// <summary>Response of POST /load-data.</summary>
public sealed class DatasetReport
{
    public string DataDirectory { get; set; } = "";
    public string AssignmentSource { get; set; } = "";
    public int SectionsTotal { get; set; }
    public int SectionsSchedulable { get; set; }
    public int CurriculumClasses { get; set; }
    public int AssignmentRows { get; set; }
    public int PlaceholderRows { get; set; }
    public int ZeroWorkloadRows { get; set; }
    public int TeachersWithAssignments { get; set; }
    public int TeachersWithoutAssignments { get; set; }
    public int LessonRequirements { get; set; }
    public int PeriodsDemanded { get; set; }
    public int PeriodsSchedulable { get; set; }
    public int WeeklyTeachingCapacity { get; set; }
    public List<string> LoadWarnings { get; set; } = [];
    public List<string> PreSolveFindings { get; set; } = [];
    public List<DataConflict> DataConflicts { get; set; } = [];
    public List<WorkloadLine> WorkloadReconciliation { get; set; } = [];
}

public sealed class WorkloadLine
{
    public string TeacherCode { get; set; } = "";
    public string TeacherName { get; set; } = "";
    public int AssignmentWorkload { get; set; }
    public int CurriculumDemand { get; set; }
    public int Difference => CurriculumDemand - AssignmentWorkload;
}
