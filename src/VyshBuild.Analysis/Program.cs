using VyshBuild.Analysis;
using VyshBuild.Contracts;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddProblemDetails();
builder.Services.AddDependency("Store", builder.Configuration["Services:Store"] ?? "http://127.0.0.1:5081",
    TimeSpan.FromSeconds(5));
builder.Services.AddSingleton(new ReportStore(builder.Configuration["DataDirectory"]
    ?? Path.Combine(AppContext.BaseDirectory, "data")));

var app = builder.Build();
app.UseExceptionHandler();
app.UseDependencyErrors();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/reports", async (
    Submission submission, ReportStore reports, IHttpClientFactory clients, CancellationToken cancellationToken) =>
{
    if (await reports.FindAsync(submission.Id, cancellationToken) is { } existing)
        return Results.Ok(existing);

    var store = new ServiceClient(clients, "Store");
    var bytes = await store.ReadBytesAsync($"/submissions/{submission.Id}/artifact", cancellationToken);
    var report = BuildAnalyzer.Analyze(submission, bytes!, cancellationToken);
    return Results.Ok(await reports.SaveAsync(report, cancellationToken));
});

app.MapGet("/reports/{id:guid}", async (Guid id, ReportStore reports, CancellationToken cancellationToken) =>
    await reports.FindAsync(id, cancellationToken) is { } report
        ? Results.Ok(report)
        : Results.NotFound());

app.MapGet("/assignments/{assignmentId}/reports", async (
    string assignmentId, ReportStore reports, CancellationToken cancellationToken) =>
    Results.Ok(await reports.ListAsync(assignmentId, cancellationToken)));

app.Run();
