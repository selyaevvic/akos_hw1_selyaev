using VyshBuild.Contracts;
using VyshBuild.Store;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = SubmissionUpload.MaxRequestBytes);
builder.Services.AddProblemDetails();
builder.Services.AddSingleton(new ArtifactStore(builder.Configuration["DataDirectory"]
    ?? Path.Combine(AppContext.BaseDirectory, "data")));

var app = builder.Build();
app.UseExceptionHandler();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPut("/submissions/{id:guid}", async (
    Guid id, HttpRequest request, ArtifactStore store, CancellationToken cancellationToken) =>
{
    var (upload, error) = await SubmissionUpload.ReadAsync(request, cancellationToken);
    if (error is not null)
        return error;

    var submission = await store.SaveAsync(id, upload!, cancellationToken);
    return submission is null
        ? Results.Conflict()
        : Results.Created($"/submissions/{id}", submission);
});

app.MapGet("/submissions/{id:guid}", async (
    Guid id, ArtifactStore store, CancellationToken cancellationToken) =>
    await store.FindAsync(id, cancellationToken) is { } submission
        ? Results.Ok(submission)
        : Results.NotFound());

app.MapGet("/submissions/{id:guid}/artifact", async (
    Guid id, ArtifactStore store, CancellationToken cancellationToken) =>
    await store.FindAsync(id, cancellationToken) is { } submission
        ? Results.File(store.ArtifactPath(id), "application/octet-stream", submission.FileName)
        : Results.NotFound());

app.MapGet("/assignments/{assignmentId}/submissions", async (
    string assignmentId, ArtifactStore store, CancellationToken cancellationToken) =>
    Results.Ok(await store.ListAsync(assignmentId, cancellationToken)));

app.Run();
