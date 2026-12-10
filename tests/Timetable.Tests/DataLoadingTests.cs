using Timetable.Core.Constraints;
using Timetable.Core.Data;
using Timetable.Core.Domain;
using Xunit;

namespace Timetable.Tests;

public class DataLoadingTests
{
    [Fact]
    public void Sections_json_has_41_sections_11_of_them_pre_primary()
    {
        var ds = TestData.Dataset;
        Assert.Equal(41, ds.Sections.Count);
        Assert.Equal(11, ds.Sections.Count(s => s.IsPrePrimary));
        Assert.Contains(ds.Sections, s => s.Id == "class-10-lily" && s.DisplayName == "Grade 10 - Lily" && s.CurriculumKey == "Class 10");
    }

    [Fact]
    public void Curriculum_has_12_classes_each_totalling_52_periods()
    {
        var ds = TestData.Dataset;
        Assert.Equal(12, ds.Curriculum.Count);
        Assert.All(ds.Curriculum, kv => Assert.Equal(52, kv.Value.Sum(i => i.PeriodsPerWeek)));
    }

    [Fact]
    public void Curriculum_parses_types_and_block_flags()
    {
        var c1 = TestData.Dataset.Curriculum["Class 1"];
        var gk = Assert.Single(c1, i => i.Name == "G.K./Moral");
        Assert.Equal(1, gk.PeriodsPerDay);
        Assert.False(gk.IsBlock);

        var gl = Assert.Single(c1, i => i.Name == "Games / Library");
        Assert.True(gl.IsActivity);
        Assert.True(gl.IsBlock);
        Assert.Equal(["Games", "Library"], gl.Options);
    }

    [Fact]
    public void Assignment_markdown_yields_210_real_rows_32_placeholders_44_teachers()
    {
        var ds = TestData.Dataset;
        Assert.Equal(210, ds.Assignments.Count(a => !a.IsPlaceholder));
        Assert.Equal(32, ds.Assignments.Count(a => a.IsPlaceholder));
        Assert.Equal(44, ds.Assignments.Where(a => !a.IsPlaceholder).Select(a => a.TeacherCode).Distinct().Count());
        Assert.Equal(12, ds.TeachersWithoutAssignments.Count);
        Assert.Equal("Ashish Thakur", ds.Teachers["RVS115"].Name);
    }

    [Fact]
    public void Bell_schedule_gives_52_teaching_slots_in_26_pairs_with_breaks_detected()
    {
        var grid = new SlotGrid(TestData.Dataset.Bell);
        Assert.Equal(52, grid.TotalSlots);
        Assert.Equal(26, grid.TotalPairs);
        Assert.Equal([(1, 2), (3, 4), (5, 6), (7, 8)], grid.Pairs[WeekDay.MONDAY]);
        Assert.Equal([(1, 2), (3, 4), (5, 6), (7, 8), (9, 10)], grid.Pairs[WeekDay.FRIDAY]);
        Assert.Equal(new HashSet<int> { 2, 4, 6 }, grid.BreakAfter[WeekDay.MONDAY].ToHashSet());
        Assert.Equal(new HashSet<int> { 2, 4 }, grid.BreakAfter[WeekDay.SATURDAY].ToHashSet());
        Assert.Equal(new HashSet<int> { 1, 2, 3, 4 }, grid.Morning[WeekDay.FRIDAY].ToHashSet());
    }

    [Fact]
    public void Scheduling_rules_json_is_loaded_with_soft_weights()
    {
        var rules = TestData.Dataset.Rules;
        Assert.Contains(rules, r => r.Id == "H1" && r.Tier == "mandatoryHard");
        Assert.Contains(rules, r => r.Id == "H5" && r.Tier == "blockAndLayout");
        Assert.Equal(10, rules.Single(r => r.Id == "PR-MATH").PenaltyWeight);
    }

    [Fact]
    public void Text_helpers_match_engine_semantics()
    {
        Assert.Equal("english", TextUtil.FirstWord("  English   Literature "));
        Assert.True(TextUtil.SameName("G.K./Moral", "g.k./moral"));
        Assert.Equal(2, Xlsx.ColumnIndex("C7"));
        Assert.Equal(27, Xlsx.ColumnIndex("AB1"));
    }

    [Fact]
    public void Excel_round_trip_loads_section_level_rows()
    {
        var input = TestData.Resolve();
        var path = Path.Combine(Path.GetTempPath(), $"tt-{Guid.NewGuid():N}.xlsx");
        try
        {
            ExcelAssignmentLoader.Export(path, input.Requirements.Where(r => r.IsTeacherBooked)
                .Select(r => (r.Section, new AssignmentRow(r.Teacher!.Code, r.Teacher.Name, r.Section.CurriculumKey, r.Section.Id, "Subject", r.Item.Name, r.Item.PeriodsPerWeek, "test"))));

            var loaded = ExcelAssignmentLoader.Load(path, TestData.Dataset.Sections);
            Assert.Equal(input.Requirements.Count(r => r.IsTeacherBooked), loaded.Rows.Count);
            Assert.All(loaded.Rows, r => Assert.NotNull(r.SectionId));
            Assert.Empty(loaded.Warnings);

            var first = input.Requirements.First(r => r.IsTeacherBooked);
            Assert.Contains(loaded.Rows, r => r.SectionId == first.Section.Id && r.Subject == first.Item.Name && r.TeacherCode == first.Teacher!.Code);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
