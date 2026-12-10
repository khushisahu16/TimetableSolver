using System.Text.RegularExpressions;

namespace Timetable.Core.Data;

public static partial class TextUtil
{
    /// <summary>Trim, collapse whitespace, lower-case — used for every name comparison.</summary>
    public static string Normalize(string? value) =>
        WhitespaceRegex().Replace((value ?? string.Empty).Trim(), " ").ToLowerInvariant();

    /// <summary>L1/B4: first token after trim, case-insensitive ("English Language" → "english").</summary>
    public static string FirstWord(string value)
    {
        var n = Normalize(value);
        var space = n.IndexOf(' ');
        return space < 0 ? n : n[..space];
    }

    public static bool SameName(string? a, string? b) => Normalize(a) == Normalize(b);

    /// <summary>Splits a markdown table row "| a | b |" into trimmed cells. Returns null for non-table lines.</summary>
    public static string[]? SplitMarkdownRow(string line)
    {
        var t = line.Trim();
        if (!t.StartsWith('|')) return null;
        t = t.Trim('|');
        return t.Split('|').Select(c => c.Trim().Trim('`').Trim()).ToArray();
    }

    public static bool IsSeparatorRow(string[] cells) =>
        cells.All(c => c.Length == 0 || c.All(ch => ch is '-' or ':' or ' '));

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
