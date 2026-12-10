using Timetable.Core;
using Timetable.Core.Reporting;
using Timetable.Core.Solver;
using Xunit;

namespace Timetable.Tests;

public class ResolutionTests
{
    [Fact]
    public void Pre_primary_is_excluded_and_30_sections_are_schedulable()
    {
        var input = TestData.Resolve();
        Assert.Equal(30, input.SchedulableSections.Count);
        Assert.Equal(11, input.ExcludedSections.Count);
        Assert.Equal(11, input.DataConflicts.Count(c => c.Type == ConflictTypes.ExcludedPrePrimary));
        Assert.Equal(30 * 52, input.PeriodsDemanded);
    }

    [Fact]
    public void Placeholder_rows_are_reported_and_never_scheduled()
    {
        var input = TestData.Resolve();
        var c = Assert.Single(input.DataConflicts, c => c.Type == ConflictTypes.UnassignedTeacher && c.Section == "Grade 9 - Lily" && c.Subject == "English Language");
        Assert.Equal(ConflictSeverity.Error, c.Severity);
        Assert.DoesNotContain(input.Requirements, r => r.Section.Id == "class-9-lily" && r.Item.Name == "English Language");
        Assert.DoesNotContain(input.Requirements, r => r.Teacher?.Code == "UNASSIGNED-TT");
        Assert.Contains(input.Unschedulable["class-9-lily"], u => u.Item.Name == "English Language");
    }

    [Fact]
    public void Missing_assignment_is_reported()
    {
        var input = TestData.Resolve();
        Assert.Contains(input.DataConflicts, c => c.Type == ConflictTypes.NoTeacherAssignment && c.Section == "Grade 8 - Lily" && c.Subject == "Mathematics");
    }

    [Fact]
    public void Zero_workload_rows_are_reconciled_by_default_and_excluded_on_request()
    {
        var reconciled = TestData.Resolve();
        var maths10 = Assert.Single(reconciled.Requirements, r => r.Section.Id == "class-10-lily" && r.Item.Name == "Mathematics");
        Assert.Equal("RVS115", maths10.Teacher!.Code);
        Assert.Contains(reconciled.DataConflicts, c => c.Type == ConflictTypes.ZeroWorkload && c.TeacherCode == "RVS115");

        var excluded = TestData.Resolve(new TimetableOptions { ZeroWorkload = ZeroWorkloadPolicy.Exclude });
        Assert.DoesNotContain(excluded.Requirements, r => r.Section.Id == "class-10-lily" && r.Item.Name == "Mathematics");
        Assert.True(excluded.PeriodsSchedulable < reconciled.PeriodsSchedulable);
    }

    [Fact]
    public void Round_robin_T3_spreads_a_class_pool_across_sections()
    {
        // Class 2 Communication has four formal teachers with workload > 0 and Grade 2 has four sections.
        var input = TestData.Resolve();
        var teachers = input.Requirements.Where(r => r.Section.CurriculumKey == "Class 2" && r.Item.Name == "Communication")
            .Select(r => r.Teacher!.Code).ToList();
        Assert.Equal(4, teachers.Count);
        Assert.Equal(4, teachers.Distinct().Count());
    }

    [Fact]
    public void Activity_groups_are_not_teacher_booked()
    {
        var input = TestData.Resolve();
        Assert.All(input.Requirements.Where(r => r.Item.IsActivity), r => Assert.False(r.IsTeacherBooked));
        var karate = input.Requirements.First(r => r.Section.Id == "class-1-lily" && r.Item.Name.StartsWith("Karate"));
        Assert.Contains(karate.ActivityInstructors, i => i.Contains("RVS188"));
    }

    [Fact]
    public void Default_dataset_has_no_blocking_pre_solve_findings_but_flags_grade_6_parity()
    {
        var input = TestData.Resolve();
        var findings = PreSolveAnalyzer.Analyze(input, new TimetableOptions());
        Assert.DoesNotContain(findings, f => f.Blocking);
        Assert.Contains(findings, f => f.RuleId == "H5" && f.Message.Contains("Grade 6 - Lily"));
    }

    [Fact]
    public void Strict_blocks_make_grade_6_provably_infeasible()
    {
        var options = new TimetableOptions { StrictBlocks = true };
        var findings = PreSolveAnalyzer.Analyze(TestData.Resolve(options), options);
        Assert.Contains(findings, f => f.Blocking && f.RuleId == "H5" && f.Message.Contains("Grade 6 - Lavender"));
    }

    [Fact]
    public void Alias_over_placeholder_makes_senior_english_violate_L1()
    {
        var options = new TimetableOptions { AliasOverridesPlaceholder = true };
        var findings = PreSolveAnalyzer.Analyze(TestData.Resolve(options), options);
        Assert.Contains(findings, f => f.Blocking && f.RuleId == "L1" && f.Message.Contains("Grade 11 - Lily"));
    }

    [Fact]
    public void Workload_reconciliation_lists_every_teacher()
    {
        var input = TestData.Resolve();
        var kajal = Assert.Single(input.Workload, w => w.TeacherCode == "RVS188");
        Assert.Equal(170, kajal.AssignmentWorkload);
        Assert.True(kajal.CurriculumDemand > 0);
    }
}
