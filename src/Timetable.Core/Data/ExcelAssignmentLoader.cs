using Timetable.Core.Domain;

namespace Timetable.Core.Data;

/// <summary>
/// Loads section-level teaching assignments from TEACHER_CLASS_ALLOCATION.xlsx ("Section Assignments" sheet).
/// Column headers are matched by synonyms because the exact export layout was not provided with the task;
/// any sheet whose name contains "assign" is accepted if "Section Assignments" is missing.
/// </summary>
public static class ExcelAssignmentLoader
{
    public const string FileName = "TEACHER_CLASS_ALLOCATION.xlsx";
    public const string PreferredSheet = "Section Assignments";

    private static readonly string[] SectionIdCols = ["section_id", "section id", "sectionid", "grade_section_id"];
    private static readonly string[] SectionDisplayCols = ["section_display", "display_name", "section display", "class section", "grade_section", "section_full", "section"];
    private static readonly string[] ClassCols = ["class", "class_name", "grade", "grade_name", "curriculum_key", "curriculumkey"];
    private static readonly string[] SectionNameCols = ["section_name", "section name", "section"];
    private static readonly string[] TeacherCodeCols = ["employee_code", "teacher_code", "emp_code", "employee code", "teacher code", "code"];
    private static readonly string[] TeacherNameCols = ["teacher_name", "teacher", "employee_name", "teacher name", "name"];
    private static readonly string[] SubjectCols = ["subject", "subject_name", "subject / activity", "subject_or_activity", "activity", "subject/activity"];
    private static readonly string[] TypeCols = ["type", "assignment_type", "subject_type"];
    private static readonly string[] WorkloadCols = ["workload_per_week", "workload", "periods_per_week", "periods / week", "ppw"];

    public sealed record Result(IReadOnlyList<AssignmentRow> Rows, string SheetName, IReadOnlyList<string> Warnings);

    public static Result Load(string path, IReadOnlyList<Section> sections)
    {
        var sheets = Xlsx.ReadAllSheets(path);
        var (sheetName, rows) = sheets.FirstOrDefault(s => s.Key.Equals(PreferredSheet, StringComparison.OrdinalIgnoreCase)) is { Key: not null } exact
            ? (exact.Key, exact.Value)
            : sheets.FirstOrDefault(s => s.Key.Contains("assign", StringComparison.OrdinalIgnoreCase)) is { Key: not null } any
                ? (any.Key, any.Value)
                : throw new InvalidDataException($"{FileName}: no '{PreferredSheet}' sheet found (sheets: {string.Join(", ", sheets.Keys)}).");

        var warnings = new List<string>();
        var headerIndex = rows.FindIndex(r => r.Any(c => Matches(c, SubjectCols)) && r.Any(c => Matches(c, TeacherCodeCols) || Matches(c, TeacherNameCols)));
        if (headerIndex < 0) throw new InvalidDataException($"{FileName}/{sheetName}: header row with subject + teacher columns not found.");

        var header = rows[headerIndex].Select(TextUtil.Normalize).ToList();
        int Col(string[] names) => header.FindIndex(h => names.Contains(h));

        var cSectionId = Col(SectionIdCols);
        var cClass = Col(ClassCols);
        var cSectionName = Col(SectionNameCols);
        var cSectionDisplay = Col(SectionDisplayCols);
        var cCode = Col(TeacherCodeCols);
        var cName = Col(TeacherNameCols);
        var cSubject = Col(SubjectCols);
        var cType = Col(TypeCols);
        var cWork = Col(WorkloadCols);
        if (cWork < 0) warnings.Add($"{sheetName}: no workload column found — workload treated as 0 (will be reconciled from curriculum).");

        var byId = sections.ToDictionary(s => TextUtil.Normalize(s.Id), s => s);
        var byDisplay = new Dictionary<string, Section>();
        foreach (var s in sections)
        {
            byDisplay.TryAdd(TextUtil.Normalize(s.DisplayName), s);
            byDisplay.TryAdd(TextUtil.Normalize($"{s.CurriculumKey} - {s.SectionName}"), s);
            byDisplay.TryAdd(TextUtil.Normalize($"{s.Grade} - {s.SectionName}"), s);
            byDisplay.TryAdd(TextUtil.Normalize($"{s.CurriculumKey} {s.SectionName}"), s);
        }

        string Cell(List<string> r, int c) => c >= 0 && c < r.Count ? r[c] : string.Empty;

        Section? ResolveSection(List<string> r)
        {
            if (byId.TryGetValue(TextUtil.Normalize(Cell(r, cSectionId)), out var s1)) return s1;
            var display = TextUtil.Normalize(Cell(r, cSectionDisplay)).Replace("grade ", "class ");
            if (byDisplay.TryGetValue(display, out var s2)) return s2;
            if (byDisplay.TryGetValue(TextUtil.Normalize(Cell(r, cSectionDisplay)), out var s3)) return s3;
            var cls = Cell(r, cClass);
            var sec = Cell(r, cSectionName);
            if (cls.Length > 0 && sec.Length > 0)
            {
                var key = TextUtil.Normalize($"{(cls.StartsWith("grade", StringComparison.OrdinalIgnoreCase) ? "Class" + cls[5..] : cls)} - {sec}");
                if (byDisplay.TryGetValue(key, out var s4)) return s4;
                if (!cls.StartsWith("class", StringComparison.OrdinalIgnoreCase) && byDisplay.TryGetValue(TextUtil.Normalize($"Class {cls} - {sec}"), out var s5)) return s5;
            }
            return null;
        }

        var result = new List<AssignmentRow>();
        for (var i = headerIndex + 1; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.All(string.IsNullOrWhiteSpace)) continue;
            var subject = Cell(r, cSubject);
            if (subject.Length == 0) continue;

            var section = ResolveSection(r);
            if (section is null)
            {
                warnings.Add($"{sheetName} row {i + 1}: section not found in sections.json — row skipped and reported ({string.Join(" | ", r)}).");
                continue;
            }

            var code = Cell(r, cCode);
            var name = Cell(r, cName);
            if (code.Length == 0 && name.Contains("unassigned", StringComparison.OrdinalIgnoreCase)) code = Teacher.PlaceholderCode;
            if (code.Length == 0) code = name;
            _ = double.TryParse(Cell(r, cWork), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var workload);

            result.Add(new AssignmentRow(
                TeacherCode: code,
                TeacherName: name.Length > 0 ? name : code,
                CurriculumKey: section.CurriculumKey,
                SectionId: section.Id,
                AssignmentType: cType >= 0 && Cell(r, cType).Length > 0 ? Cell(r, cType) : "Subject",
                Subject: subject,
                WorkloadPerWeek: (int)Math.Round(workload),
                Source: $"{FileName}/{sheetName} row {i + 1}"));
        }

        return new Result(result, sheetName, warnings);
    }

    private static bool Matches(string cell, string[] names) => names.Contains(TextUtil.Normalize(cell));

    /// <summary>Writes section-level rows in the layout this loader reads (used by the CLI "export-xlsx" command and tests).</summary>
    public static void Export(string path, IEnumerable<(Section Section, AssignmentRow Row)> rows)
    {
        var data = new List<IReadOnlyList<object?>>
        {
            new object?[] { "section_id", "section", "class", "section_name", "type", "subject", "employee_code", "teacher_name", "workload_per_week", "source" }
        };
        data.AddRange(rows.Select(x => (IReadOnlyList<object?>)new object?[]
        {
            x.Section.Id, x.Section.DisplayName, x.Section.CurriculumKey, x.Section.SectionName,
            x.Row.AssignmentType, x.Row.Subject, x.Row.TeacherCode, x.Row.TeacherName, x.Row.WorkloadPerWeek, x.Row.Source
        }));
        Xlsx.Write(path, [(PreferredSheet, data)]);
    }
}
