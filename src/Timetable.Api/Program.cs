using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using Timetable.Api.Persistence;
using Timetable.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<TimetableApiOptions>(builder.Configuration.GetSection(TimetableApiOptions.Section));

// One JSON configuration for HTTP responses and for the jsonb columns.
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    Converters = { new JsonStringEnumConverter() }
};
builder.Services.AddSingleton(json);
builder.Services.AddControllers().AddJsonOptions(o =>
{
    o.JsonSerializerOptions.Encoder = json.Encoder;
    o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "School Timetable Solver API",
        Version = "v1",
        Description = "Full-school constraint-based timetable generation with Google OR-Tools CP-SAT."
    });
    var xml = Path.Combine(AppContext.BaseDirectory, "Timetable.Api.xml");
    if (File.Exists(xml)) c.IncludeXmlComments(xml);
});

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:3000"])
    .AllowAnyHeader()
    .AllowAnyMethod()));

// PostgreSQL (optional): the API works in-memory when the database is not configured or not reachable.
var connectionString = builder.Configuration.GetConnectionString("Timetable");
var persistenceWanted = builder.Configuration.GetValue("Timetable:PersistenceEnabled", true) && !string.IsNullOrWhiteSpace(connectionString);
if (persistenceWanted)
{
    builder.Services.AddDbContext<TimetableDbContext>(o => o.UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure(3)));
    builder.Services.AddScoped<TimetableRepository>();
}
builder.Services.AddSingleton<PersistenceState>();
builder.Services.AddSingleton<TimetableService>();
builder.Services.AddHealthChecks();

var app = builder.Build();

// ── Database bootstrap ──
var state = app.Services.GetRequiredService<PersistenceState>();
if (persistenceWanted)
{
    try
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TimetableDbContext>();
        await db.Database.EnsureCreatedAsync();
        state.Available = true;
        app.Logger.LogInformation("PostgreSQL persistence enabled");
        await app.Services.GetRequiredService<TimetableService>().RestoreLatestAsync(CancellationToken.None);
    }
    catch (Exception ex)
    {
        state.Reason = ex.Message;
        app.Logger.LogWarning("PostgreSQL not reachable ({Message}) — running in-memory only", ex.Message);
    }
}
else
{
    state.Reason = "ConnectionStrings:Timetable not set or Timetable:PersistenceEnabled=false";
    app.Logger.LogInformation("Persistence disabled — running in-memory only");
}

app.UseSwagger();
app.UseSwaggerUI(c => c.DocumentTitle = "Timetable Solver API");
app.UseCors();

app.MapControllers();
app.MapHealthChecks("/health");
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapGet("/api/info", (TimetableService svc, PersistenceState ps) => Results.Ok(new
{
    engine = "Google OR-Tools CP-SAT",
    dataDirectory = svc.ResolveDataDirectory(),
    persistence = new { ps.Available, ps.Reason },
    solving = svc.IsSolving
}));

app.Run();

/// <summary>Exposed for WebApplicationFactory-based tests.</summary>
public partial class Program;
