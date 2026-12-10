namespace Timetable.Core.Constraints;

/// <summary>
/// One rule from Timetable-Engine-Rules.md expressed as CP-SAT constraints (hard) or objective terms (soft).
/// Each rule lives in its own class so the README rule-ID table maps 1:1 to code.
/// </summary>
public interface IConstraintRule
{
    /// <summary>Rule id as used in scheduling-rules.json / Timetable-Engine-Rules.md (e.g. "H1", "G2", "PR-MATH").</summary>
    string Id { get; }

    string Description { get; }

    /// <summary>"hard" or "soft".</summary>
    string Kind { get; }

    void Apply(ModelContext ctx);
}

public abstract class HardRule : IConstraintRule
{
    public abstract string Id { get; }
    public abstract string Description { get; }
    public string Kind => "hard";
    public abstract void Apply(ModelContext ctx);
}

public abstract class SoftRule : IConstraintRule
{
    public abstract string Id { get; }
    public abstract string Description { get; }
    public string Kind => "soft";
    public abstract void Apply(ModelContext ctx);
}
