using System.Text.RegularExpressions;
using Timetable.Core.Domain;

namespace Timetable.Core.Data;

/// <summary>Parses CLASS_WISE_SUBJECTS.md and TEACHER_CLASS_ASSIGNMENTS.md.</summary>
public static partial class MarkdownLoaders
{
    /// <summary>
    /// CLASS_WISE_SUBJECTS.md: a "### Class N [CN]" heading followed by a
    /// "| Type | Subject / Activity | Periods / Day | Periods / Week |" table.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<CurriculumItem>> LoadCurriculum(string path)
    {
        var result = new Dictionary<string, List<CurriculumItem>>(StringComparer.OrdinalIgnoreCase);
        string? current = null;

        foreach (var raw in File.ReadLines(path))
        {
            var heading = ClassHeadingRegex().Match(raw);
            if (heading.Success)
            {
                current = heading.Groups[1].Value.Trim();
                result[current] = [];
                continue;
            }
            if (raw.StartsWith("## ", StringComparison.Ordinal)) { current = null; continue; }
            if (current is null) continue;

            var cells = TextUtil.SplitMarkdownRow(raw);
            if (cells is not { Length: 4 }) continue;
            var type = cells[0] switch
            {
                "Subject" => CurriculumItemType.Subject,
                "Activity Group" or "Activity" => (CurriculumItemType?)CurriculumItemType.ActivityGroup,
                _ => null
            };
            if (type is null) continue;
            if (!int.TryParse(cells[2], out var ppd) || !int.TryParse(cells[3], out var ppw))
                throw new InvalidDataException($"CLASS_WISE_SUBJECTS.md: bad numbers in row '{raw.Trim()}'");

            result[current].Add(new CurriculumItem(current, cells[1], type.Value, ppd, ppw));
        }

        foreach (var (key, items) in result)
        {
            var dup = items.GroupBy(i => TextUtil.Normalize(i.Name)).FirstOrDefault(g => g.Count() > 1);
            if (dup is not null) throw new InvalidDataException($"CLASS_WISE_SUBJECTS.md: '{dup.Key}' listed twice for {key}.");
        }

        return result.ToDictionary(k => k.Key, k => (IReadOnlyList<CurriculumItem>)k.Value, StringComparer.OrdinalIgnoreCase);
    }

    public sealed record AssignmentMarkdown(
        IReadOnlyList<AssignmentRow> Rows,
        IReadOnlyDictionary<string, Teacher> Roster,
        IReadOnlyList<Teacher> TeachersWithoutAssignments);

    /// <summary>
    /// TEACHER_CLASS_ASSIGNMENTS.md (class-level view):
    ///  • §2 roster table  | # | Code | Teacher | …
    ///  • §3 "### `UNASSIGNED-TT` — …" table | Class | Type | Subject / Activity |
    ///  • §4 "### `CODE` — Name" tables      | Class | Type | Subject / Activity | Periods / Week |
    ///  • §5 "Teaching staff with no active assignment" | Code | Name |
    /// </summary>
    public static AssignmentMarkdown LoadTeacherAssignments(string path)
    {
        var rows = new List<AssignmentRow>();
        var roster = new Dictionary<string, Teacher>(StringComparer.OrdinalIgnoreCase);
        var unassignedStaff = new List<Teacher>();
        string? section = null;
        string? teacherCode = null, teacherName = null;
        var inNoAssignmentTable = false;

        foreach (var raw in File.ReadLines(path))
        {
            if (raw.StartsWith("## ", StringComparison.Ordinal))
            {
                section = raw;
                teacherCode = null;
                inNoAssignmentTable = false;
                continue;
            }

            if (raw.StartsWith("### ", StringComparison.Ordinal))
            {
                var h = TeacherHeadingRegex().Match(raw.Trim());
                teacherCode = h.Success ? h.Groups[1].Value.Trim() : null;
                teacherName = h.Success ? h.Groups[2].Value.Trim() : null;
                inNoAssignmentTable = raw.Contains("no active assignment", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            var cells = TextUtil.SplitMarkdownRow(raw);
            if (cells is null || TextUtil.IsSeparatorRow(cells)) continue;

            // §2 roster
            if (section?.Contains("Roster", StringComparison.OrdinalIgnoreCase) == true && cells.Length >= 6 && int.TryParse(cells[0], out _))
            {
                roster[cells[1]] = new Teacher(cells[1], cells[2]);
                continue;
            }

            // §5 staff without assignment
            if (inNoAssignmentTable && cells.Length == 2 && cells[0] != "Code")
            {
                unassignedStaff.Add(new Teacher(cells[0], cells[1]));
                continue;
            }

            if (teacherCode is null || !cells[0].StartsWith("Class ", StringComparison.OrdinalIgnoreCase)) continue;

            if (cells.Length == 3 && teacherCode.Equals(Teacher.PlaceholderCode, StringComparison.OrdinalIgnoreCase))
            {
                rows.Add(new AssignmentRow(Teacher.PlaceholderCode, "Unassigned Teacher", cells[0], null, cells[1], cells[2], 0, "TEACHER_CLASS_ASSIGNMENTS.md §3"));
            }
            else if (cells.Length == 4 && int.TryParse(cells[3], out var workload))
            {
                rows.Add(new AssignmentRow(teacherCode, teacherName ?? teacherCode, cells[0], null, cells[1], cells[2], workload, "TEACHER_CLASS_ASSIGNMENTS.md §4"));
                roster.TryAdd(teacherCode, new Teacher(teacherCode, teacherName ?? teacherCode));
            }
        }

        return new AssignmentMarkdown(rows, roster, unassignedStaff);
    }

    [GeneratedRegex(@"^###\s+(Class\s+\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ClassHeadingRegex();

    // ### `RVS115` — Ashish Thakur   (em dash, en dash or hyphen)
    [GeneratedRegex(@"^###\s+`([^`]+)`\s+[—–-]\s+(.+)$")]
    private static partial Regex TeacherHeadingRegex();
}
