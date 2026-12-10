using Timetable.Core;
using Timetable.Core.Data;
using Timetable.Core.Domain;

namespace Timetable.Tests;

internal static class TestData
{
    private static readonly Lazy<SchoolDataset> Cached = new(() => DatasetLoader.Load(DataDirectory));

    public static SchoolDataset Dataset => Cached.Value;

    /// <summary>Repository data/ folder, found by walking up from the test binary.</summary>
    public static string DataDirectory
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "data");
                if (File.Exists(Path.Combine(candidate, "sections.json"))) return candidate;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not find the repository data/ folder.");
        }
    }

    public static ResolvedInput Resolve(TimetableOptions? options = null) =>
        AssignmentResolver.Resolve(Dataset, options ?? new TimetableOptions());

    public static TimetableOptions Fast(params string[] sections) => new()
    {
        TimeLimitSeconds = 30,
        Workers = 4,
        SectionFilter = sections.Length > 0 ? sections : null
    };
}
