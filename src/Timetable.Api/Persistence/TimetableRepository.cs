using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Timetable.Core.Domain;
using Timetable.Core.Reporting;

namespace Timetable.Api.Persistence;

/// <summary>Stores generation runs (summary + normalised lessons + conflicts + full JSON) in PostgreSQL.</summary>
public sealed class TimetableRepository(TimetableDbContext db, JsonSerializerOptions json)
{
    public async Task<Guid> SaveRunAsync(TimetableResult result, CancellationToken ct)
    {
        var id = Guid.TryParse(result.RunId, out var g) ? g : Guid.NewGuid();
        var run = new TimetableRunEntity
        {
            Id = id,
            CreatedAt = result.GeneratedAt,
            Status = result.Solver.Status,
            Success = result.Success,
            WallTimeMs = result.Solver.WallTimeMs,
            TimeLimitSeconds = result.Solver.TimeLimitSeconds,
            ObjectiveValue = result.Solver.ObjectiveValue,
            SectionsScheduled = result.Summary.SectionsScheduled,
            SlotsScheduled = result.Summary.TotalSlotsScheduled,
            HardConstraintsSatisfied = result.Validation.HardConstraintsSatisfied,
            OptionsJson = JsonSerializer.Serialize(result.Solver.Options, json),
            SummaryJson = JsonSerializer.Serialize(result.Summary, json),
            ResultJson = JsonSerializer.Serialize(result, json)
        };

        var sectionIds = result.Sections.ToDictionary(s => s.DisplayName, s => s.Id);
        foreach (var (sectionName, days) in result.SectionTimetables)
            foreach (var (day, lessons) in days)
                foreach (var l in lessons.Where(l => l.Kind != "FREE"))
                    run.Lessons.Add(new TimetableLessonEntity
                    {
                        RunId = id,
                        SectionId = sectionIds.GetValueOrDefault(sectionName, sectionName),
                        SectionName = sectionName,
                        Day = day,
                        DayNumber = Enum.TryParse<WeekDay>(day, out var wd) ? (int)wd : 0,
                        Period = l.Period,
                        Slot = l.Slot,
                        Subject = l.Subject,
                        TeacherCode = l.TeacherCode,
                        TeacherName = l.TeacherName,
                        IsActivity = l.IsActivity,
                        Kind = l.Kind
                    });

        run.Conflicts.AddRange(result.DataConflicts.Select(c => new TimetableConflictEntity
        {
            RunId = id, Category = "data", Type = c.Type, Severity = c.Severity, Section = c.Section, Subject = c.Subject,
            TeacherCode = c.TeacherCode, RuleId = c.RuleId, Message = c.Message
        }));
        run.Conflicts.AddRange(result.SchedulingConflicts.Select(m => new TimetableConflictEntity
        {
            RunId = id, Category = "scheduling", Type = "SCHEDULING", Severity = result.Success ? ConflictSeverity.Info : ConflictSeverity.Error, Message = m
        }));

        db.Runs.Add(run);
        await db.SaveChangesAsync(ct);
        return id;
    }

    public async Task SaveDatasetLoadAsync(DatasetReport report, CancellationToken ct)
    {
        db.DatasetLoads.Add(new DatasetLoadEntity
        {
            Id = Guid.NewGuid(),
            LoadedAt = DateTimeOffset.UtcNow,
            DataDirectory = report.DataDirectory,
            AssignmentSource = report.AssignmentSource,
            ReportJson = JsonSerializer.Serialize(report, json)
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<RunListItem>> ListRunsAsync(int take, CancellationToken ct) =>
        await db.Runs.AsNoTracking()
            .OrderByDescending(r => r.CreatedAt)
            .Take(take)
            .Select(r => new RunListItem(r.Id, r.CreatedAt, r.Status, r.Success, r.WallTimeMs, r.ObjectiveValue, r.SectionsScheduled, r.SlotsScheduled, r.HardConstraintsSatisfied))
            .ToListAsync(ct);

    public async Task<TimetableResult?> GetRunAsync(Guid id, CancellationToken ct)
    {
        var jsonText = await db.Runs.AsNoTracking().Where(r => r.Id == id).Select(r => r.ResultJson).FirstOrDefaultAsync(ct);
        return jsonText is null ? null : JsonSerializer.Deserialize<TimetableResult>(jsonText, json);
    }

    public async Task<TimetableResult?> GetLatestSuccessfulAsync(CancellationToken ct)
    {
        var jsonText = await db.Runs.AsNoTracking().Where(r => r.Success).OrderByDescending(r => r.CreatedAt).Select(r => r.ResultJson).FirstOrDefaultAsync(ct);
        return jsonText is null ? null : JsonSerializer.Deserialize<TimetableResult>(jsonText, json);
    }
}

public sealed record RunListItem(Guid Id, DateTimeOffset CreatedAt, string Status, bool Success, long WallTimeMs, double? ObjectiveValue, int SectionsScheduled, int SlotsScheduled, bool HardConstraintsSatisfied);
