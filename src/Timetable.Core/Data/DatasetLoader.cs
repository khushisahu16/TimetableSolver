using Timetable.Core.Domain;

namespace Timetable.Core.Data;

/// <summary>
/// Reads every provided file into a <see cref="SchoolDataset"/>. Pure I/O + parsing — no scheduling decisions here.
/// </summary>
public static class DatasetLoader
{
    public const string SectionsFile = "sections.json";
    public const string BellFile = "bell-schedule.json";
    public const string RulesFile = "scheduling-rules.json";
    public const string CurriculumFile = "CLASS_WISE_SUBJECTS.md";
    public const string AssignmentsFile = "TEACHER_CLASS_ASSIGNMENTS.md";
    public const string AliasesFile = "subject-aliases.json";
    public const string OverridesFile = "overrides.json";

    public static SchoolDataset Load(string dataDirectory)
    {
        if (!Directory.Exists(dataDirectory))
            throw new DirectoryNotFoundException($"Data directory not found: {Path.GetFullPath(dataDirectory)}");

        string Required(string file)
        {
            // Accept both the flat layout and the original package layout (datasets/ sub-folder).
            foreach (var candidate in new[] { Path.Combine(dataDirectory, file), Path.Combine(dataDirectory, "datasets", file), Path.Combine(dataDirectory, "candidate-data", file) })
                if (File.Exists(candidate)) return candidate;
            throw new FileNotFoundException($"Required dataset file '{file}' not found under {Path.GetFullPath(dataDirectory)}");
        }

        var warnings = new List<string>();
        var sections = JsonLoaders.LoadSections(Required(SectionsFile));
        var bell = JsonLoaders.LoadBellSchedule(Required(BellFile));
        var rules = JsonLoaders.LoadRules(Required(RulesFile));
        var curriculum = MarkdownLoaders.LoadCurriculum(Required(CurriculumFile));
        var md = MarkdownLoaders.LoadTeacherAssignments(Required(AssignmentsFile));
        var aliases = JsonLoaders.LoadAliases(Path.Combine(dataDirectory, AliasesFile));
        var overrides = JsonLoaders.LoadOverrides(Path.Combine(dataDirectory, OverridesFile));

        IReadOnlyList<AssignmentRow> assignments;
        string source;
        var excelPath = new[] { Path.Combine(dataDirectory, ExcelAssignmentLoader.FileName), Path.Combine(dataDirectory, "datasets", ExcelAssignmentLoader.FileName) }
            .FirstOrDefault(File.Exists);

        if (excelPath is not null)
        {
            var excel = ExcelAssignmentLoader.Load(excelPath, sections);
            assignments = excel.Rows;
            source = $"Excel ({ExcelAssignmentLoader.FileName} / {excel.SheetName}, section-level)";
            warnings.AddRange(excel.Warnings);
        }
        else
        {
            assignments = md.Rows;
            source = $"Markdown ({AssignmentsFile}, class-level)";
            warnings.Add(
                $"{ExcelAssignmentLoader.FileName} was not found in the data folder. Section-level assignments were derived from the " +
                $"class-level {AssignmentsFile} using the production round-robin rule T3 (section index mod teacher-pool size). " +
                "Drop the workbook into the data folder to load the 587 section-level rows instead.");
        }

        var teachers = new Dictionary<string, Teacher>(md.Roster, StringComparer.OrdinalIgnoreCase);
        foreach (var r in assignments.Where(a => !a.IsPlaceholder))
            teachers.TryAdd(r.TeacherCode, new Teacher(r.TeacherCode, r.TeacherName));

        return new SchoolDataset
        {
            DataDirectory = Path.GetFullPath(dataDirectory),
            Sections = sections,
            Curriculum = curriculum,
            Assignments = assignments,
            Teachers = teachers,
            Bell = bell,
            Rules = rules,
            SubjectAliases = aliases,
            Overrides = overrides,
            AssignmentSource = source,
            LoadWarnings = warnings,
            TeachersWithoutAssignments = md.TeachersWithoutAssignments
        };
    }
}
