using Timetable.Core.Domain;
using Timetable.Core.Reporting;

namespace Timetable.Core.Data;

/// <summary>Output of normalisation: what the solver must schedule, and everything that could not be scheduled (with reasons).</summary>
public sealed class ResolvedInput
{
    public required SchoolDataset Dataset { get; init; }
    public required IReadOnlyList<Section> SchedulableSections { get; init; }
    public required IReadOnlyList<Section> ExcludedSections { get; init; }
    public required IReadOnlyList<LessonRequirement> Requirements { get; init; }

    /// <summary>Curriculum demand that cannot be scheduled (no real teacher) — keyed by section id.</summary>
    public required IReadOnlyDictionary<string, List<(CurriculumItem Item, string Reason)>> Unschedulable { get; init; }

    public required List<DataConflict> DataConflicts { get; init; }
    public required List<WorkloadLine> Workload { get; init; }
    public required int PlaceholderRows { get; init; }
    public required int ZeroWorkloadRows { get; init; }

    public int PeriodsDemanded => SchedulableSections.Sum(s => Dataset.Curriculum.TryGetValue(s.CurriculumKey, out var c) ? c.Sum(i => i.PeriodsPerWeek) : 0);
    public int PeriodsSchedulable => Requirements.Sum(r => r.Item.PeriodsPerWeek);
}

/// <summary>
/// Turns curriculum (per grade) + teaching assignments (per class or per section) into per-section
/// <see cref="LessonRequirement"/>s with exactly one formally-assigned teacher each (T2).
///
/// Resolution order for a Subject item of section S (class C, index i within C ordered by P6):
///   1. Exact-name assignment rows for S (section-level) or C (class-level), real teachers with workload &gt; 0.
///   2. Same, workload = 0 (only when ZeroWorkloadPolicy = Reconcile) → reported ZERO_WORKLOAD.
///   3. If no exact real row and no exact UNASSIGNED-TT row: alias rows (subject-aliases.json) → reported ALIAS_TEACHER_MATCH.
///   4. Pool chosen → teacher = pool[i mod pool.Count]  (production rule T3 round-robin).
///   5. Else exact UNASSIGNED-TT row → UNASSIGNED_TEACHER (not scheduled, DATA-1/T4).  Else NO_TEACHER_ASSIGNMENT.
/// Activity groups are never teacher-booked (T6/AC8); their instructors are attached for display only.
/// </summary>
public static class AssignmentResolver
{
    public static ResolvedInput Resolve(SchoolDataset ds, TimetableOptions options)
    {
        var conflicts = new List<DataConflict>();
        var requirements = new List<LessonRequirement>();
        var unschedulable = new Dictionary<string, List<(CurriculumItem, string)>>();
        var usedRows = new HashSet<AssignmentRow>(ReferenceEqualityComparer.Instance);
        var reportedZero = new HashSet<AssignmentRow>(ReferenceEqualityComparer.Instance);

        var ordered = ds.Sections
            .OrderBy(s => s.IsPrePrimary ? 0 : 1).ThenBy(s => s.ClassNumber)
            .ThenBy(s => SectionOrder(s.SectionName)).ThenBy(s => s.SectionName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (options.SectionFilter is { Count: > 0 } filter)
            ordered = ordered.Where(s => filter.Contains(s.Id, StringComparer.OrdinalIgnoreCase)).ToList();

        var schedulable = new List<Section>();
        var excluded = new List<Section>();

        foreach (var s in ordered)
        {
            if (s.IsPrePrimary && !options.IncludePrePrimary)
            {
                excluded.Add(s);
                conflicts.Add(new DataConflict
                {
                    Type = ConflictTypes.ExcludedPrePrimary, Severity = ConflictSeverity.Info, Section = s.DisplayName, SectionId = s.Id, RuleId = "P4",
                    Message = $"{s.DisplayName} excluded from auto-generation (P4: Pre-Primary excluded in production; no curriculum for '{s.CurriculumKey}' in {DatasetLoader.CurriculumFile})."
                });
                continue;
            }
            if (!ds.Curriculum.TryGetValue(s.CurriculumKey, out var items) || items.Count == 0)
            {
                excluded.Add(s);
                conflicts.Add(new DataConflict
                {
                    Type = ConflictTypes.MissingCurriculum, Section = s.DisplayName, SectionId = s.Id,
                    Message = $"No curriculum found for '{s.CurriculumKey}' — section cannot be scheduled."
                });
                continue;
            }
            schedulable.Add(s);
        }

        // Curriculum sanity: every class must total the weekly capacity (52).
        foreach (var key in schedulable.Select(s => s.CurriculumKey).Distinct())
        {
            var total = ds.Curriculum[key].Sum(i => i.PeriodsPerWeek);
            if (total != ds.Bell.WeeklyTeachingCapacity)
                conflicts.Add(new DataConflict
                {
                    Type = ConflictTypes.CurriculumTotalMismatch, Severity = total > ds.Bell.WeeklyTeachingCapacity ? ConflictSeverity.Error : ConflictSeverity.Warning,
                    Subject = key, RuleId = "H8",
                    Message = $"{key}: curriculum totals {total} ppw but the bell schedule offers {ds.Bell.WeeklyTeachingCapacity} teaching slots."
                });
        }

        var sectionIndexInClass = schedulable.GroupBy(s => s.CurriculumKey)
            .SelectMany(g => g.Select((s, i) => (s.Id, i)))
            .ToDictionary(x => x.Id, x => x.i);

        foreach (var s in schedulable)
        {
            var rowsForSection = ds.Assignments
                .Where(a => a.SectionId is not null
                    ? a.SectionId.Equals(s.Id, StringComparison.OrdinalIgnoreCase)
                    : a.CurriculumKey.Equals(s.CurriculumKey, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var idx = sectionIndexInClass[s.Id];

            foreach (var item in ds.Curriculum[s.CurriculumKey])
            {
                if (item.PeriodsPerWeek <= 0)
                {
                    conflicts.Add(new DataConflict
                    {
                        Type = ConflictTypes.ZeroWorkload, Severity = ConflictSeverity.Info, Section = s.DisplayName, SectionId = s.Id, Subject = item.Name, RuleId = "H10",
                        Message = $"Curriculum item '{item.Name}' has periodsPerWeek ≤ 0 — excluded (H10)."
                    });
                    continue;
                }

                if (item.IsActivity)
                {
                    var instructors = rowsForSection
                        .Where(r => !r.IsPlaceholder && item.Options.Any(o => TextUtil.SameName(o, r.Subject)))
                        .ToList();
                    instructors.ForEach(r => usedRows.Add(r));
                    requirements.Add(new LessonRequirement(requirements.Count, s, item, null,
                        "activity group — instructors not teacher-booked (T6/AC8)",
                        instructors.Select(r => $"{r.TeacherName} ({r.TeacherCode}) – {r.Subject}").Distinct().ToList()));
                    continue;
                }

                var exact = rowsForSection.Where(r => TextUtil.SameName(r.Subject, item.Name)).ToList();
                var exactReal = exact.Where(r => !r.IsPlaceholder).ToList();
                var exactPlaceholder = exact.Where(r => r.IsPlaceholder).ToList();

                var pool = PickPool(exactReal, options);
                var via = "exact";
                if (pool.Count == 0 && (exactPlaceholder.Count == 0 || options.AliasOverridesPlaceholder)
                    && ds.SubjectAliases.TryGetValue(item.Name, out var aliasNames))
                {
                    var aliasRows = rowsForSection.Where(r => !r.IsPlaceholder && aliasNames.Any(a => TextUtil.SameName(a, r.Subject))).ToList();
                    pool = PickPool(aliasRows, options);
                    via = "alias";
                }

                if (pool.Count > 0)
                {
                    var chosen = pool[idx % pool.Count];
                    usedRows.Add(chosen);
                    var teacher = ds.Teachers.TryGetValue(chosen.TeacherCode, out var t) ? t : new Teacher(chosen.TeacherCode, chosen.TeacherName);
                    var how = pool.Count > 1
                        ? $"{via} match, round-robin T3 (section #{idx + 1} of class → pool member {idx % pool.Count + 1}/{pool.Count})"
                        : $"{via} match ({chosen.Source})";
                    requirements.Add(new LessonRequirement(requirements.Count, s, item, teacher, how, []));

                    if (chosen.IsZeroWorkload && reportedZero.Add(chosen))
                        conflicts.Add(new DataConflict
                        {
                            Type = ConflictTypes.ZeroWorkload, Severity = ConflictSeverity.Warning, Section = chosen.SectionId is null ? null : s.DisplayName,
                            SectionId = chosen.SectionId, Subject = $"{chosen.CurriculumKey} / {chosen.Subject}", TeacherCode = chosen.TeacherCode, RuleId = "H10",
                            Message = $"{chosen.TeacherName} ({chosen.TeacherCode}) is formally assigned {chosen.Subject} for {chosen.CurriculumKey} with workload_per_week = 0. " +
                                      "Reconciled: teacher kept (T2), weekly periods taken from the curriculum (H8)."
                        });

                    if (via == "alias")
                        conflicts.Add(new DataConflict
                        {
                            Type = ConflictTypes.AliasTeacherMatch, Severity = ConflictSeverity.Warning, Section = s.DisplayName, SectionId = s.Id, Subject = item.Name, TeacherCode = chosen.TeacherCode,
                            Message = $"No assignment row named '{item.Name}' for {s.CurriculumKey}; used {chosen.TeacherName}'s '{chosen.Subject}' assignment via {DatasetLoader.AliasesFile}."
                        });

                    if (exactPlaceholder.Count > 0)
                        conflicts.Add(new DataConflict
                        {
                            Type = ConflictTypes.UnassignedTeacherCovered, Severity = ConflictSeverity.Warning, Section = s.DisplayName, SectionId = s.Id, Subject = item.Name,
                            TeacherCode = chosen.TeacherCode, RuleId = "DATA-1",
                            Message = $"An UNASSIGNED-TT row exists for {s.CurriculumKey} {item.Name}, but {chosen.TeacherName} ({chosen.TeacherCode}) also holds a formal " +
                                      $"assignment for it. Without section-level data the real teacher is used; confirm which sections the placeholder belongs to."
                        });
                    continue;
                }

                string reason;
                if (exactPlaceholder.Count > 0)
                {
                    reason = "UNASSIGNED-TT placeholder";
                    exactPlaceholder.ForEach(r => usedRows.Add(r));
                    conflicts.Add(new DataConflict
                    {
                        Type = ConflictTypes.UnassignedTeacher, Section = s.DisplayName, SectionId = s.Id, Subject = item.Name, TeacherCode = Teacher.PlaceholderCode, RuleId = "DATA-1",
                        Message = $"Assignment row uses UNASSIGNED-TT — cannot schedule until teacher assigned ({item.PeriodsPerWeek} periods/week left unfilled)."
                    });
                }
                else
                {
                    var zeroOnly = exactReal.Count > 0 && options.ZeroWorkload == ZeroWorkloadPolicy.Exclude;
                    reason = zeroOnly ? "zero-workload assignment excluded (H10)" : "no teaching assignment";
                    conflicts.Add(new DataConflict
                    {
                        Type = zeroOnly ? ConflictTypes.ZeroWorkload : ConflictTypes.NoTeacherAssignment, Section = s.DisplayName, SectionId = s.Id, Subject = item.Name,
                        TeacherCode = zeroOnly ? exactReal[0].TeacherCode : null, RuleId = zeroOnly ? "H10" : "T2",
                        Message = zeroOnly
                            ? $"Only zero-workload assignment(s) exist ({string.Join(", ", exactReal.Select(r => r.TeacherCode))}); excluded by policy — {item.PeriodsPerWeek} periods/week unfilled."
                            : $"No teaching_assignments row (exact, alias or placeholder) covers '{item.Name}' for {s.CurriculumKey} — {item.PeriodsPerWeek} periods/week unfilled."
                    });
                }
                if (!unschedulable.TryGetValue(s.Id, out var list)) unschedulable[s.Id] = list = [];
                list.Add((item, reason));
            }
        }

        ApplyMergeRules(ds, requirements, conflicts);
        ValidateOverrides(ds, schedulable, conflicts);
        ReportUnusedRows(ds, schedulable, usedRows, conflicts);

        // Zero-workload rows that were never chosen are still reported (never silently ignored).
        foreach (var r in ds.Assignments.Where(a => a.IsZeroWorkload && !reportedZero.Contains(a)))
        {
            if (conflicts.Any(c => c.Type == ConflictTypes.ZeroWorkload && c.TeacherCode == r.TeacherCode && c.Subject == $"{r.CurriculumKey} / {r.Subject}")) continue;
            conflicts.Add(new DataConflict
            {
                Type = ConflictTypes.ZeroWorkload, Severity = ConflictSeverity.Info, SectionId = r.SectionId, Subject = $"{r.CurriculumKey} / {r.Subject}", TeacherCode = r.TeacherCode, RuleId = "H10",
                Message = $"{r.TeacherName} ({r.TeacherCode}): workload_per_week = 0 for {r.CurriculumKey} {r.Subject}; not used " +
                          (options.ZeroWorkload == ZeroWorkloadPolicy.Exclude ? "(excluded by policy)." : "(another teacher with workload > 0 covers it, or the subject is not in the curriculum).")
            });
        }

        if (ds.Overrides.TeacherAvailability.Count == 0)
            conflicts.Add(new DataConflict
            {
                Type = ConflictTypes.AssumptionTeacherAvailability, Severity = ConflictSeverity.Info, RuleId = "H2",
                Message = "teacher_availability is empty in the source database — every teacher is assumed available for every teaching slot. Add entries to overrides.json to enforce off-days."
            });
        conflicts.Add(new DataConflict
        {
            Type = ConflictTypes.AssumptionRooms, Severity = ConflictSeverity.Info, RuleId = "R1-R2",
            Message = "Rooms not scheduled: 9 generic classrooms for 41 sections, no Computer/Science Lab or Sports Ground, room_type_id null (production R5: rooms inactive)."
        });

        var workload = BuildWorkload(ds, requirements);

        return new ResolvedInput
        {
            Dataset = ds,
            SchedulableSections = schedulable,
            ExcludedSections = excluded,
            Requirements = requirements,
            Unschedulable = unschedulable,
            DataConflicts = conflicts,
            Workload = workload,
            PlaceholderRows = ds.Assignments.Count(a => a.IsPlaceholder),
            ZeroWorkloadRows = ds.Assignments.Count(a => a.IsZeroWorkload)
        };
    }

    private static List<AssignmentRow> PickPool(List<AssignmentRow> rows, TimetableOptions options)
    {
        // Distinct teachers, stable order: workload > 0 first; zero-workload only as a reconciled fallback.
        var positive = rows.Where(r => r.WorkloadPerWeek > 0).GroupBy(r => r.TeacherCode).Select(g => g.First()).ToList();
        if (positive.Count > 0) return positive;
        return options.ZeroWorkload == ZeroWorkloadPolicy.Reconcile
            ? rows.Where(r => r.IsZeroWorkload).GroupBy(r => r.TeacherCode).Select(g => g.First()).ToList()
            : [];
    }

    /// <summary>P6: Lily → Lavender → Lotus → Marigold, unknown names last.</summary>
    public static int SectionOrder(string name) => TextUtil.Normalize(name) switch
    {
        "lily" => 0, "lavender" => 1, "lotus" => 2, "marigold" => 3, _ => 99
    };

    private static void ApplyMergeRules(SchoolDataset ds, List<LessonRequirement> reqs, List<DataConflict> conflicts)
    {
        foreach (var rule in ds.Overrides.MergedSections)
        {
            var members = rule.SectionIds
                .Select(id => reqs.FirstOrDefault(r => r.Section.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && TextUtil.SameName(r.Item.Name, rule.Subject)))
                .ToList();
            if (members.Count < 2 || members.Any(m => m is null))
            {
                conflicts.Add(new DataConflict
                {
                    Type = ConflictTypes.InvalidOverride, Severity = ConflictSeverity.Warning, Subject = rule.Subject, RuleId = "M1",
                    Message = $"Merge rule for '{rule.Subject}' ({string.Join(", ", rule.SectionIds)}) ignored: every section must exist and have a schedulable '{rule.Subject}' requirement."
                });
                continue;
            }
            var master = members[0]!;
            foreach (var m in members.Skip(1))
            {
                if (m!.Teacher?.Code == master.Teacher?.Code) continue;
                conflicts.Add(new DataConflict
                {
                    Type = ConflictTypes.MergeTeacherMismatch, Severity = ConflictSeverity.Warning, Section = m.Section.DisplayName, SectionId = m.Section.Id, Subject = rule.Subject, RuleId = "M5",
                    Message = $"Merged with {master.Section.DisplayName}: teacher {m.Teacher?.Code ?? "-"} replaced by master's {master.Teacher?.Code ?? "-"} (M5 exact cell copy)."
                });
                reqs[m.Index] = m with { Teacher = master.Teacher, TeacherResolution = $"merged with {master.Section.DisplayName} (M1-M5)" };
            }
        }
    }

    private static void ValidateOverrides(SchoolDataset ds, List<Section> schedulable, List<DataConflict> conflicts)
    {
        var keys = schedulable.Select(s => s.CurriculumKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Known(string key, string subject) =>
            ds.Curriculum.TryGetValue(key, out var items) && items.Any(i => TextUtil.SameName(i.Name, subject));

        foreach (var d in ds.Overrides.DayRestrictions.Where(d => keys.Contains(d.CurriculumKey) && !Known(d.CurriculumKey, d.Subject)))
            conflicts.Add(new DataConflict { Type = ConflictTypes.InvalidOverride, Severity = ConflictSeverity.Warning, Subject = d.Subject, RuleId = "H6", Message = $"Day restriction for unknown subject '{d.Subject}' in {d.CurriculumKey} ignored." });
        foreach (var f in ds.Overrides.FixedSlots.Where(f => keys.Contains(f.CurriculumKey) && !Known(f.CurriculumKey, f.Subject)))
            conflicts.Add(new DataConflict { Type = ConflictTypes.InvalidOverride, Severity = ConflictSeverity.Warning, Subject = f.Subject, RuleId = "H9", Message = $"Fixed slots for unknown subject '{f.Subject}' in {f.CurriculumKey} ignored." });
        foreach (var a in ds.Overrides.TeacherAvailability.Where(a => !ds.Teachers.ContainsKey(a.TeacherCode)))
            conflicts.Add(new DataConflict { Type = ConflictTypes.InvalidOverride, Severity = ConflictSeverity.Warning, TeacherCode = a.TeacherCode, RuleId = "H2", Message = $"Availability for unknown teacher '{a.TeacherCode}' ignored." });
    }

    private static void ReportUnusedRows(SchoolDataset ds, List<Section> schedulable, HashSet<AssignmentRow> used, List<DataConflict> conflicts)
    {
        var keys = schedulable.Select(s => s.CurriculumKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var r in ds.Assignments.Where(r => !used.Contains(r) && keys.Contains(r.CurriculumKey)))
        {
            var items = ds.Curriculum[r.CurriculumKey];
            var inCurriculum = items.Any(i => TextUtil.SameName(i.Name, r.Subject) || i.Options.Any(o => TextUtil.SameName(o, r.Subject)))
                || ds.SubjectAliases.Any(a => a.Value.Any(v => TextUtil.SameName(v, r.Subject)) && items.Any(i => TextUtil.SameName(i.Name, a.Key)));

            if (r.IsPlaceholder && inCurriculum) continue; // already reported per section as UNASSIGNED_TEACHER(_COVERED)
            conflicts.Add(new DataConflict
            {
                Type = inCurriculum ? ConflictTypes.AssignmentUnused : ConflictTypes.AssignmentNotInCurriculum,
                Severity = ConflictSeverity.Info, SectionId = r.SectionId, Subject = $"{r.CurriculumKey} / {r.Subject}", TeacherCode = r.TeacherCode, RuleId = "T2",
                Message = inCurriculum
                    ? $"{r.TeacherName} ({r.TeacherCode}) – {r.Subject} ({r.WorkloadPerWeek} ppw) not used: another formal assignment or an explicit UNASSIGNED-TT row takes precedence."
                    : $"{r.TeacherName} ({r.TeacherCode}) – '{r.Subject}' ({r.WorkloadPerWeek} ppw) has no matching subject/activity in the {r.CurriculumKey} curriculum."
            });
        }
    }

    private static List<WorkloadLine> BuildWorkload(SchoolDataset ds, List<LessonRequirement> reqs)
    {
        var demand = reqs.Where(r => r.IsTeacherBooked).GroupBy(r => r.Teacher!.Code)
            .ToDictionary(g => g.Key, g => g.Sum(r => r.Item.PeriodsPerWeek), StringComparer.OrdinalIgnoreCase);
        var declared = ds.Assignments.Where(a => !a.IsPlaceholder).GroupBy(a => a.TeacherCode)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.WorkloadPerWeek), StringComparer.OrdinalIgnoreCase);

        return declared.Keys.Union(demand.Keys, StringComparer.OrdinalIgnoreCase)
            .Select(code => new WorkloadLine
            {
                TeacherCode = code,
                TeacherName = ds.Teachers.TryGetValue(code, out var t) ? t.Name : code,
                AssignmentWorkload = declared.GetValueOrDefault(code),
                CurriculumDemand = demand.GetValueOrDefault(code)
            })
            .OrderByDescending(w => w.CurriculumDemand).ThenBy(w => w.TeacherCode)
            .ToList();
    }
}
