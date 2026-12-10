using Microsoft.EntityFrameworkCore;

namespace Timetable.Api.Persistence;

public sealed class TimetableRunEntity
{
    public Guid Id { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string Status { get; set; } = "";
    public bool Success { get; set; }
    public long WallTimeMs { get; set; }
    public int TimeLimitSeconds { get; set; }
    public double? ObjectiveValue { get; set; }
    public int SectionsScheduled { get; set; }
    public int SlotsScheduled { get; set; }
    public bool HardConstraintsSatisfied { get; set; }
    public string OptionsJson { get; set; } = "{}";
    public string SummaryJson { get; set; } = "{}";
    public string ResultJson { get; set; } = "{}";
    public List<TimetableLessonEntity> Lessons { get; set; } = [];
    public List<TimetableConflictEntity> Conflicts { get; set; } = [];
}

public sealed class TimetableLessonEntity
{
    public long Id { get; set; }
    public Guid RunId { get; set; }
    public string SectionId { get; set; } = "";
    public string SectionName { get; set; } = "";
    public string Day { get; set; } = "";
    public int DayNumber { get; set; }
    public int Period { get; set; }
    public string Slot { get; set; } = "";
    public string Subject { get; set; } = "";
    public string? TeacherCode { get; set; }
    public string? TeacherName { get; set; }
    public bool IsActivity { get; set; }
    public string Kind { get; set; } = "";
}

public sealed class TimetableConflictEntity
{
    public long Id { get; set; }
    public Guid RunId { get; set; }
    public string Category { get; set; } = "";
    public string Type { get; set; } = "";
    public string Severity { get; set; } = "";
    public string? Section { get; set; }
    public string? Subject { get; set; }
    public string? TeacherCode { get; set; }
    public string? RuleId { get; set; }
    public string Message { get; set; } = "";
}

public sealed class DatasetLoadEntity
{
    public Guid Id { get; set; }
    public DateTimeOffset LoadedAt { get; set; }
    public string DataDirectory { get; set; } = "";
    public string AssignmentSource { get; set; } = "";
    public string ReportJson { get; set; } = "{}";
}

/// <summary>EF Core context. Tables/columns are snake_case to match database/schema.sql.</summary>
public sealed class TimetableDbContext(DbContextOptions<TimetableDbContext> options) : DbContext(options)
{
    public DbSet<TimetableRunEntity> Runs => Set<TimetableRunEntity>();
    public DbSet<TimetableLessonEntity> Lessons => Set<TimetableLessonEntity>();
    public DbSet<TimetableConflictEntity> Conflicts => Set<TimetableConflictEntity>();
    public DbSet<DatasetLoadEntity> DatasetLoads => Set<DatasetLoadEntity>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<TimetableRunEntity>(e =>
        {
            e.ToTable("timetable_runs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(32);
            e.Property(x => x.Success).HasColumnName("success");
            e.Property(x => x.WallTimeMs).HasColumnName("wall_time_ms");
            e.Property(x => x.TimeLimitSeconds).HasColumnName("time_limit_seconds");
            e.Property(x => x.ObjectiveValue).HasColumnName("objective_value");
            e.Property(x => x.SectionsScheduled).HasColumnName("sections_scheduled");
            e.Property(x => x.SlotsScheduled).HasColumnName("slots_scheduled");
            e.Property(x => x.HardConstraintsSatisfied).HasColumnName("hard_constraints_satisfied");
            e.Property(x => x.OptionsJson).HasColumnName("options").HasColumnType("jsonb");
            e.Property(x => x.SummaryJson).HasColumnName("summary").HasColumnType("jsonb");
            e.Property(x => x.ResultJson).HasColumnName("result").HasColumnType("jsonb");
            e.HasIndex(x => x.CreatedAt).HasDatabaseName("ix_timetable_runs_created_at");
            e.HasMany(x => x.Lessons).WithOne().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Conflicts).WithOne().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TimetableLessonEntity>(e =>
        {
            e.ToTable("timetable_lessons");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            e.Property(x => x.RunId).HasColumnName("run_id");
            e.Property(x => x.SectionId).HasColumnName("section_id").HasMaxLength(64);
            e.Property(x => x.SectionName).HasColumnName("section_name").HasMaxLength(128);
            e.Property(x => x.Day).HasColumnName("day").HasMaxLength(16);
            e.Property(x => x.DayNumber).HasColumnName("day_number");
            e.Property(x => x.Period).HasColumnName("period");
            e.Property(x => x.Slot).HasColumnName("slot").HasMaxLength(8);
            e.Property(x => x.Subject).HasColumnName("subject").HasMaxLength(128);
            e.Property(x => x.TeacherCode).HasColumnName("teacher_code").HasMaxLength(32);
            e.Property(x => x.TeacherName).HasColumnName("teacher_name").HasMaxLength(128);
            e.Property(x => x.IsActivity).HasColumnName("is_activity");
            e.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(16);
            e.HasIndex(x => new { x.RunId, x.SectionId }).HasDatabaseName("ix_timetable_lessons_run_section");
            e.HasIndex(x => new { x.RunId, x.TeacherCode }).HasDatabaseName("ix_timetable_lessons_run_teacher");
            // Database-level guarantee mirroring H3 (one lesson per section slot) for every stored run.
            // H1 is not a unique index because merged sections (M1) legitimately share one teacher-slot.
            e.HasIndex(x => new { x.RunId, x.SectionId, x.DayNumber, x.Period }).IsUnique().HasDatabaseName("ux_timetable_lessons_section_slot");
        });

        b.Entity<TimetableConflictEntity>(e =>
        {
            e.ToTable("timetable_conflicts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            e.Property(x => x.RunId).HasColumnName("run_id");
            e.Property(x => x.Category).HasColumnName("category").HasMaxLength(16);
            e.Property(x => x.Type).HasColumnName("type").HasMaxLength(64);
            e.Property(x => x.Severity).HasColumnName("severity").HasMaxLength(16);
            e.Property(x => x.Section).HasColumnName("section").HasMaxLength(128);
            e.Property(x => x.Subject).HasColumnName("subject").HasMaxLength(160);
            e.Property(x => x.TeacherCode).HasColumnName("teacher_code").HasMaxLength(32);
            e.Property(x => x.RuleId).HasColumnName("rule_id").HasMaxLength(32);
            e.Property(x => x.Message).HasColumnName("message");
            e.HasIndex(x => new { x.RunId, x.Category }).HasDatabaseName("ix_timetable_conflicts_run_category");
        });

        b.Entity<DatasetLoadEntity>(e =>
        {
            e.ToTable("dataset_loads");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.LoadedAt).HasColumnName("loaded_at");
            e.Property(x => x.DataDirectory).HasColumnName("data_directory");
            e.Property(x => x.AssignmentSource).HasColumnName("assignment_source");
            e.Property(x => x.ReportJson).HasColumnName("report").HasColumnType("jsonb");
        });
    }
}
