using Timetable.Core.Constraints;
using Timetable.Core.Data;
using Timetable.Core.Domain;
using Timetable.Core.Solver;

namespace Timetable.Core.Reporting;

/// <summary>Turns solver placements into the JSON contract: section views, teacher views, summary, conflicts, validation.</summary>
public static class ResultBuilder
{
    public static TimetableResult Build(
        ResolvedInput input,
        TimetableOptions options,
        SolveOutcome outcome,
        IReadOnlyList<Finding> findings,
        IReadOnlyList<string> diagnosis)
    {
        var grid = new SlotGrid(input.Dataset.Bell);
        var result = new TimetableResult
        {
            Success = outcome.HasSolution,
            Solver = new SolverInfo
            {
                Status = outcome.StatusName,
                ProvenBy = outcome.ProvenBy,
                WallTimeMs = outcome.WallTimeMs,
                TimeLimitSeconds = options.TimeLimitSeconds,
                ObjectiveValue = outcome.ObjectiveValue,
                BestObjectiveBound = outcome.BestBound,
                Workers = options.Workers,
                Variables = outcome.Variables,
                Constraints = outcome.Constraints,
                ConstraintsByRule = outcome.ConstraintsByRule.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key, kv => kv.Value),
                Options = new RunOptionsEcho
                {
                    StrictBlocks = options.StrictBlocks,
                    AliasOverridesPlaceholder = options.AliasOverridesPlaceholder,
                    ZeroWorkloadPolicy = options.ZeroWorkload.ToString(),
                    IncludePrePrimary = options.IncludePrePrimary,
                    SoftConstraints = options.SoftConstraints,
                    RandomSeed = options.RandomSeed
                }
            },
            DataConflicts = input.DataConflicts
                .OrderBy(c => c.Severity switch { ConflictSeverity.Error => 0, ConflictSeverity.Warning => 1, _ => 2 })
                .ThenBy(c => c.Type).ThenBy(c => c.SectionId).ThenBy(c => c.Subject)
                .ToList(),
            Assumptions = Assumptions(input, options)
        };

        if (!outcome.HasSolution)
        {
            result.SchedulingConflicts.AddRange(findings.Where(f => f.Blocking).Select(f => $"[{f.RuleId}] {f.Message}"));
            result.SchedulingConflicts.AddRange(diagnosis);
            if (outcome.ModelValidationError is not null) result.SchedulingConflicts.Add($"Model invalid: {outcome.ModelValidationError}");
            if (result.SchedulingConflicts.Count == 0)
                result.SchedulingConflicts.Add(outcome.Status == Google.OrTools.Sat.CpSolverStatus.Unknown
                    ? $"No solution found within {options.TimeLimitSeconds}s (status UNKNOWN). Increase timeLimitSeconds."
                    : "Solver proved the model infeasible; enable diagnoseInfeasibility for a per-section explanation.");
        }
        else
        {
            // Non-blocking findings are still worth surfacing.
            result.SchedulingConflicts.AddRange(findings.Where(f => !f.Blocking).Select(f => $"[{f.RuleId}] (info) {f.Message}"));
        }

        var placements = outcome.Placements;
        var cell = placements.ToDictionary(p => (p.Requirement.Section.Id, p.Day, p.Period));

        // ── Section timetables (all schedulable sections, FREE cells for unfilled demand) ──
        foreach (var s in input.SchedulableSections)
        {
            var unfilled = input.Unschedulable.GetValueOrDefault(s.Id) ?? [];
            var days = new Dictionary<string, List<SectionLesson>>();
            foreach (var d in grid.Days)
            {
                var lessons = new List<SectionLesson>();
                foreach (var p in grid.Periods[d])
                {
                    var info = grid.Info(d, p);
                    if (cell.TryGetValue((s.Id, d, p), out var pl))
                    {
                        lessons.Add(new SectionLesson
                        {
                            Period = p, Slot = info.Slot, Start = info.Start.ToString("HH:mm"), End = info.End.ToString("HH:mm"),
                            Subject = pl.Requirement.Item.Name,
                            TeacherCode = pl.Requirement.IsTeacherBooked ? pl.Requirement.Teacher!.Code : null,
                            TeacherName = pl.Requirement.IsTeacherBooked ? pl.Requirement.Teacher!.Name : null,
                            IsActivity = pl.Requirement.Item.IsActivity,
                            Kind = pl.IsBlock ? "BLOCK" : "SINGLE",
                            Note = pl.Requirement.Item.IsActivity && pl.Requirement.ActivityInstructors.Count > 0
                                ? "Instructors (not booked, T6): " + string.Join("; ", pl.Requirement.ActivityInstructors)
                                : null
                        });
                    }
                    else if (outcome.HasSolution)
                    {
                        lessons.Add(new SectionLesson
                        {
                            Period = p, Slot = info.Slot, Start = info.Start.ToString("HH:mm"), End = info.End.ToString("HH:mm"),
                            Subject = "FREE", Kind = "FREE",
                            Note = unfilled.Count > 0 ? "Unfilled demand: " + string.Join(", ", unfilled.Select(u => $"{u.Item.Name} ({u.Reason})")) : null
                        });
                    }
                }
                days[d.ToString()] = lessons;
            }
            if (outcome.HasSolution) result.SectionTimetables[s.DisplayName] = days;

            var demanded = input.Dataset.Curriculum[s.CurriculumKey].Sum(i => i.PeriodsPerWeek);
            result.Sections.Add(new SectionSummary
            {
                Id = s.Id, DisplayName = s.DisplayName, Grade = s.Grade, CurriculumKey = s.CurriculumKey, Capacity = grid.TotalSlots,
                Demanded = demanded,
                Schedulable = input.Requirements.Where(r => r.Section.Id == s.Id).Sum(r => r.Item.PeriodsPerWeek),
                Scheduled = placements.Count(p => p.Requirement.Section.Id == s.Id),
                UnfilledSubjects = unfilled.Select(u => $"{u.Item.Name} ×{u.Item.PeriodsPerWeek} – {u.Reason}").ToList()
            });
        }
        foreach (var s in input.ExcludedSections)
            result.Sections.Add(new SectionSummary { Id = s.Id, DisplayName = s.DisplayName, Grade = s.Grade, CurriculumKey = s.CurriculumKey, Excluded = true, Capacity = grid.TotalSlots });

        // ── Teacher timetables ──
        var teachers = input.Requirements.Where(r => r.IsTeacherBooked).Select(r => r.Teacher!).DistinctBy(t => t.Code).ToList();
        var duplicateNames = teachers.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var t in teachers.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            var mine = placements.Where(p => p.Requirement.IsTeacherBooked && p.Requirement.Teacher!.Code == t.Code).ToList();
            var key = duplicateNames.Contains(t.Name) ? $"{t.Name} ({t.Code})" : t.Name;
            if (outcome.HasSolution)
                result.TeacherTimetables[key] = grid.Days.ToDictionary(d => d.ToString(), d => mine.Where(p => p.Day == d).OrderBy(p => p.Period)
                    .Select(p => new TeacherLesson
                    {
                        Period = p.Period, Slot = grid.Info(d, p.Period).Slot,
                        Section = p.Requirement.Section.DisplayName, SectionId = p.Requirement.Section.Id, Subject = p.Requirement.Item.Name
                    }).ToList());

            var reqs = input.Requirements.Where(r => r.IsTeacherBooked && r.Teacher!.Code == t.Code).ToList();
            result.Teachers.Add(new TeacherSummary
            {
                Code = t.Code, Name = t.Name,
                PeriodsPerWeek = reqs.Sum(r => r.Item.PeriodsPerWeek),
                SectionsTaught = reqs.Select(r => r.Section.Id).Distinct().Count(),
                Subjects = reqs.Select(r => $"{r.Item.Name} – {r.Section.DisplayName}").ToList()
            });
        }

        // ── Summary ──
        var unassignedSectionSubjects = input.DataConflicts.Count(c => c.Type == ConflictTypes.UnassignedTeacher);
        result.Summary = new RunSummary
        {
            SectionsTotal = input.Dataset.Sections.Count,
            SectionsScheduled = outcome.HasSolution ? input.SchedulableSections.Count : 0,
            SectionsFullyScheduled = outcome.HasSolution
                ? result.Sections.Count(s => !s.Excluded && s.Scheduled == s.Demanded && s.Demanded == grid.TotalSlots)
                : 0,
            SectionsExcluded = input.ExcludedSections.Count,
            TotalSlotsCapacity = input.SchedulableSections.Count * grid.TotalSlots,
            TotalSlotsDemanded = input.PeriodsDemanded,
            TotalSlotsSchedulable = input.PeriodsSchedulable,
            TotalSlotsScheduled = placements.Count,
            TotalSlotsUnfilled = input.SchedulableSections.Count * grid.TotalSlots - placements.Count,
            TeachersInvolved = teachers.Count,
            AssignmentRowsLoaded = input.Dataset.Assignments.Count,
            AssignmentSource = input.Dataset.AssignmentSource,
            UnassignedPlaceholderRows = input.PlaceholderRows,
            UnassignedSectionSubjects = unassignedSectionSubjects,
            ZeroWorkloadRows = input.ZeroWorkloadRows,
            SplitBlocks = outcome.ExtraSplits
        };

        result.Validation = outcome.HasSolution
            ? SolutionValidator.Validate(input, placements, options)
            : new ValidationReport { HardConstraintsSatisfied = false };

        return result;
    }

    private static List<string> Assumptions(ResolvedInput input, TimetableOptions options)
    {
        var list = new List<string>(input.Dataset.LoadWarnings)
        {
            "Teacher availability table is empty in the source DB → all teachers available for every teaching slot (H2) unless overrides.json says otherwise.",
            "Activity groups (e.g. 'Games / Library', 'Karate / Gymnastics / Skating') are scheduled as whole-class activity periods; instructors are not teacher-booked (T6/AC8).",
            "Rooms are not allocated (R1–R2 optional; 9 generic rooms for 41 sections, no labs; production R5 has rooms inactive).",
            $"Mathematics 'morning' = periods before lunch from bell-schedule.json morningPeriods (1–4 on every day).",
            options.ZeroWorkload == ZeroWorkloadPolicy.Reconcile
                ? "Zero-workload assignment rows keep the teacher (T2) and take weekly periods from the curriculum (H8); each is listed in dataConflicts."
                : "Zero-workload assignment rows are excluded (strict H10); affected subjects are reported as unfilled.",
            options.StrictBlocks
                ? "StrictBlocks: block subjects are never split beyond the unavoidable odd period."
                : "Block subjects may be split into two singles only when the slot-pair arithmetic requires it (penalised, reported as H5-SPLIT) — mirrors production force-fill."
        };
        if (!options.IncludePrePrimary)
            list.Add($"Pre-Primary sections ({input.ExcludedSections.Count(s => s.IsPrePrimary)}) excluded per P4 — no curriculum exists for them in the dataset.");
        return list;
    }
}
