using Microsoft.AspNetCore.Mvc;
using Timetable.Api.Models;
using Timetable.Api.Persistence;
using Timetable.Api.Services;
using Timetable.Core.Reporting;

namespace Timetable.Api.Controllers;

[ApiController]
[Route("api/timetable")]
[Produces("application/json")]
public sealed class TimetableController(TimetableService service) : ControllerBase
{
    /// <summary>Load and validate the dataset; returns summary, data conflicts, workload reconciliation and pre-solve findings.</summary>
    [HttpPost("load-data")]
    [ProducesResponseType<DatasetReport>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DatasetReport>> LoadData([FromBody] GenerateRequest? request, CancellationToken ct) =>
        Ok(await service.LoadDataAsync(request ?? new GenerateRequest(), ct));

    /// <summary>Build the CP-SAT model, solve, and return timetables + conflicts + validation (synchronous; up to the time limit).</summary>
    [HttpPost("generate")]
    [ProducesResponseType<TimetableResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TimetableResult>> Generate([FromBody] GenerateRequest? request, CancellationToken ct)
    {
        var result = await service.GenerateAsync(request ?? new GenerateRequest(), ct);
        return result is null
            ? Problem(title: "A solve is already running", detail: $"Started at {service.SolveStartedAt:O}. Try again when it finishes.", statusCode: StatusCodes.Status409Conflict)
            : Ok(result);
    }

    /// <summary>Solver state and the latest run summary.</summary>
    [HttpGet("status")]
    public ActionResult<object> Status() => Ok(new
    {
        solving = service.IsSolving,
        solveStartedAt = service.SolveStartedAt,
        dataLoaded = service.LastReport is not null,
        lastRun = service.LastResult is { } r ? new { r.RunId, r.GeneratedAt, r.Success, r.Solver, r.Summary, r.Validation.HardConstraintsSatisfied } : null
    });

    /// <summary>Latest full result (same JSON as POST /generate).</summary>
    [HttpGet("result")]
    public ActionResult<TimetableResult> Result() => Latest() is { } r ? Ok(r) : NoRun();

    /// <summary>All section timetables (+ per-section summary).</summary>
    [HttpGet("sections")]
    public ActionResult<object> Sections() =>
        Latest() is { } r ? Ok(new { r.RunId, sections = r.Sections, timetables = r.SectionTimetables }) : NoRun();

    /// <summary>One section by id (e.g. class-10-lily) or display name (e.g. "Grade 10 - Lily").</summary>
    [HttpGet("sections/{id}")]
    public ActionResult<object> Section(string id)
    {
        if (Latest() is not { } r) return NoRun();
        var s = r.Sections.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || x.DisplayName.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (s is null) return NotFound(Problem404($"Section '{id}' not found."));
        return Ok(new { r.RunId, section = s, timetable = r.SectionTimetables.GetValueOrDefault(s.DisplayName) });
    }

    /// <summary>All teacher timetables (+ load summary).</summary>
    [HttpGet("teachers")]
    public ActionResult<object> Teachers() =>
        Latest() is { } r ? Ok(new { r.RunId, teachers = r.Teachers, timetables = r.TeacherTimetables }) : NoRun();

    /// <summary>One teacher by employee code (e.g. RVS188) or name.</summary>
    [HttpGet("teachers/{code}")]
    public ActionResult<object> Teacher(string code)
    {
        if (Latest() is not { } r) return NoRun();
        var t = r.Teachers.FirstOrDefault(x => x.Code.Equals(code, StringComparison.OrdinalIgnoreCase) || x.Name.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (t is null) return NotFound(Problem404($"Teacher '{code}' not found."));
        var key = r.TeacherTimetables.ContainsKey(t.Name) ? t.Name : $"{t.Name} ({t.Code})";
        return Ok(new { r.RunId, teacher = t, timetable = r.TeacherTimetables.GetValueOrDefault(key) });
    }

    /// <summary>Data gaps + scheduling conflicts + validation of the latest run (or of the loaded dataset if no run yet).</summary>
    [HttpGet("conflicts")]
    public ActionResult<object> Conflicts()
    {
        if (Latest() is { } r)
            return Ok(new { source = "run", r.RunId, r.Solver.Status, r.DataConflicts, r.SchedulingConflicts, r.Validation, r.Assumptions });
        if (service.LastReport is { } rep)
            return Ok(new { source = "load-data", status = "NOT_RUN", dataConflicts = rep.DataConflicts, schedulingConflicts = rep.PreSolveFindings });
        return NoRun();
    }

    /// <summary>Run history stored in PostgreSQL (empty when persistence is disabled).</summary>
    [HttpGet("runs")]
    public async Task<ActionResult<IReadOnlyList<RunListItem>>> Runs([FromQuery] int take = 20, CancellationToken ct = default) =>
        Ok(await service.ListRunsAsync(Math.Clamp(take, 1, 200), ct));

    [HttpGet("runs/{id:guid}")]
    public async Task<ActionResult<TimetableResult>> Run(Guid id, CancellationToken ct) =>
        await service.GetRunAsync(id, ct) is { } r ? Ok(r) : NotFound(Problem404($"Run {id} not found."));

    private TimetableResult? Latest() => service.LastResult;

    private ObjectResult NoRun() =>
        NotFound(Problem404("No timetable has been generated yet. Call POST /api/timetable/generate first."));

    private ProblemDetails Problem404(string detail) => new() { Title = "Not found", Detail = detail, Status = 404 };
}
