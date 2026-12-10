using Timetable.Core;
using Timetable.Core.Domain;
using Timetable.Core.Reporting;
using Timetable.Core.Solver;
using Xunit;

namespace Timetable.Tests;

/// <summary>End-to-end CP-SAT tests on subsets of the real data (seconds each). The full school run is tagged FullRun.</summary>
public class SolverTests
{
    [Fact]
    public void Grade_10_sections_solve_and_pass_independent_validation()
    {
        var result = TimetableEngine.Generate(TestData.Dataset, TestData.Fast("class-10-lily", "class-10-lavender"));

        Assert.True(result.Success, string.Join("; ", result.SchedulingConflicts));
        Assert.True(result.Validation.HardConstraintsSatisfied, string.Join("; ", result.Validation.HardRuleChecks.Where(c => !c.Passed).SelectMany(c => c.Samples)));
        Assert.Equal(result.Summary.TotalSlotsSchedulable, result.Summary.TotalSlotsScheduled);
        Assert.Equal(2, result.SectionTimetables.Count);
        Assert.Equal(10, result.SectionTimetables["Grade 10 - Lily"]["FRIDAY"].Count);
    }

    [Fact]
    public void Shared_teachers_are_never_double_booked_across_grades()
    {
        // Physics (RVS136) and Accounts (RVS85) are shared by Grades 9–12.
        var ids = new[] { "class-9-lily", "class-10-lily", "class-11-lily", "class-12-lily" };
        var result = TimetableEngine.Generate(TestData.Dataset, TestData.Fast(ids));

        Assert.True(result.Success);
        Assert.True(result.Validation.HardRuleChecks.Single(c => c.RuleId == "H1").Passed);
        foreach (var (_, days) in result.TeacherTimetables)
            foreach (var (_, lessons) in days)
                Assert.Equal(lessons.Count, lessons.Select(l => l.Period).Distinct().Count());
    }

    [Fact]
    public void Grade_11_respects_G1_G2_and_L1()
    {
        var result = TimetableEngine.Generate(TestData.Dataset, TestData.Fast("class-11-lily"));
        Assert.True(result.Success);
        var checks = result.Validation.HardRuleChecks.ToDictionary(c => c.RuleId);
        Assert.True(checks["G1"].Passed);
        Assert.True(checks["G2"].Passed);
        Assert.True(checks["L1"].Passed);
        Assert.True(checks["H5/B1"].Passed);
    }

    [Fact]
    public void Grade_6_needs_exactly_one_penalised_split_and_is_infeasible_in_strict_mode()
    {
        var relaxed = TimetableEngine.Generate(TestData.Dataset, TestData.Fast("class-6-lily"));
        Assert.True(relaxed.Success);
        Assert.Equal(1, relaxed.Summary.SplitBlocks);

        var strictOptions = TestData.Fast("class-6-lily");
        strictOptions.StrictBlocks = true;
        var strict = TimetableEngine.Generate(TestData.Dataset, strictOptions);
        Assert.False(strict.Success);
        Assert.Equal("INFEASIBLE", strict.Solver.Status);
        Assert.Contains(strict.SchedulingConflicts, m => m.StartsWith("[H5]"));
    }

    [Fact]
    public void Alias_scenario_returns_INFEASIBLE_with_an_L1_explanation()
    {
        var options = TestData.Fast("class-11-lily");
        options.AliasOverridesPlaceholder = true;
        var result = TimetableEngine.Generate(TestData.Dataset, options);

        Assert.False(result.Success);
        Assert.Equal("INFEASIBLE", result.Solver.Status);
        Assert.Equal("pre-solve analysis", result.Solver.ProvenBy);
        Assert.Contains(result.SchedulingConflicts, m => m.StartsWith("[L1]") && m.Contains("English Language"));
    }

    [Fact]
    public void Infeasibility_found_by_CP_SAT_is_diagnosed_per_section_and_rule()
    {
        // Pin Grade 11 Accounts (11 ppw) to two days: no pre-solve check catches it, CP-SAT proves it, the diagnoser names H6.
        var ds = TestData.Dataset;
        var restricted = new SchoolDataset
        {
            DataDirectory = ds.DataDirectory, Sections = ds.Sections, Curriculum = ds.Curriculum, Assignments = ds.Assignments,
            Teachers = ds.Teachers, Bell = ds.Bell, Rules = ds.Rules, SubjectAliases = ds.SubjectAliases,
            AssignmentSource = ds.AssignmentSource, LoadWarnings = ds.LoadWarnings, TeachersWithoutAssignments = ds.TeachersWithoutAssignments,
            Overrides = ds.Overrides with { DayRestrictions = [new DayRestriction("Class 11", "Accounts", [WeekDay.MONDAY, WeekDay.TUESDAY])] }
        };

        var result = TimetableEngine.Generate(restricted, TestData.Fast("class-11-lily"));
        Assert.False(result.Success);
        Assert.Equal("INFEASIBLE", result.Solver.Status);
        Assert.Equal("CP-SAT", result.Solver.ProvenBy);
        Assert.Contains(result.SchedulingConflicts, m => m.Contains("Grade 11 - Lily") && m.Contains("H6"));
    }

    [Fact]
    public void Teacher_off_day_override_is_respected()
    {
        // Build a dataset copy with an H2 override for the Grade 10 Physics teacher.
        var ds = TestData.Dataset;
        var physics = TestData.Resolve(TestData.Fast("class-10-lily")).Requirements.First(r => r.Item.Name == "Physics").Teacher!.Code;
        var withOverride = new SchoolDataset
        {
            DataDirectory = ds.DataDirectory, Sections = ds.Sections, Curriculum = ds.Curriculum, Assignments = ds.Assignments,
            Teachers = ds.Teachers, Bell = ds.Bell, Rules = ds.Rules, SubjectAliases = ds.SubjectAliases,
            AssignmentSource = ds.AssignmentSource, LoadWarnings = ds.LoadWarnings, TeachersWithoutAssignments = ds.TeachersWithoutAssignments,
            Overrides = ds.Overrides with { TeacherAvailability = [new TeacherAvailability(physics, [WeekDay.MONDAY, WeekDay.TUESDAY], [])] }
        };

        var result = TimetableEngine.Generate(withOverride, TestData.Fast("class-10-lily"));
        Assert.True(result.Success);
        var timetable = result.SectionTimetables["Grade 10 - Lily"];
        Assert.DoesNotContain(timetable["MONDAY"], l => l.TeacherCode == physics);
        Assert.DoesNotContain(timetable["TUESDAY"], l => l.TeacherCode == physics);
        Assert.True(result.Validation.HardRuleChecks.Single(c => c.RuleId == "H2").Passed);
    }

    [Fact]
    public void Validator_detects_a_teacher_double_booking()
    {
        var input = TestData.Resolve(TestData.Fast("class-9-lily", "class-10-lily"));
        var physics9 = input.Requirements.First(r => r.Section.Id == "class-9-lily" && r.Item.Name == "Physics");
        var physics10 = input.Requirements.First(r => r.Section.Id == "class-10-lily" && r.Item.Name == "Physics");
        Assert.Equal(physics9.Teacher!.Code, physics10.Teacher!.Code);

        var clash = new List<Placement>
        {
            new(physics9, WeekDay.MONDAY, 3, false),
            new(physics10, WeekDay.MONDAY, 3, false)
        };
        var report = SolutionValidator.Validate(input, clash, new TimetableOptions());
        Assert.False(report.HardRuleChecks.Single(c => c.RuleId == "H1").Passed);
    }

    [Fact]
    [Trait("Category", "FullRun")]
    public void Full_school_is_feasible_with_all_schedulable_periods_placed()
    {
        var result = TimetableEngine.Generate(TestData.Dataset, new TimetableOptions { TimeLimitSeconds = 180 });

        Assert.True(result.Success, string.Join("; ", result.SchedulingConflicts));
        Assert.True(result.Validation.HardConstraintsSatisfied);
        Assert.Equal(30, result.Summary.SectionsScheduled);
        Assert.Equal(result.Summary.TotalSlotsSchedulable, result.Summary.TotalSlotsScheduled);
        Assert.Equal(44, TestData.Dataset.Assignments.Where(a => !a.IsPlaceholder).Select(a => a.TeacherCode).Distinct().Count());
    }
}
