using VyshBuild.Contracts;
using VyshBuild.Gateway;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = SubmissionUpload.MaxRequestBytes);
builder.Services.AddProblemDetails();
builder.Services.AddDependency("Store", builder.Configuration["Services:Store"] ?? "http://127.0.0.1:5081",
    TimeSpan.FromSeconds(10));
builder.Services.AddDependency("Analyze", builder.Configuration["Services:Analyze"] ?? "http://127.0.0.1:5082",
    TimeSpan.FromSeconds(15));
builder.Services.AddSingleton<SubmissionGateway>();

var app = builder.Build();
app.UseExceptionHandler();
app.UseDependencyErrors();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/submissions", (HttpRequest request, SubmissionGateway gateway, CancellationToken cancellationToken) =>
    gateway.SubmitAsync(request, cancellationToken));
app.MapGet("/submissions/{id:guid}", (Guid id, SubmissionGateway gateway, CancellationToken cancellationToken) =>
    gateway.FindAsync(id, cancellationToken));
app.MapGet("/submissions/{id:guid}/artifact", (Guid id, SubmissionGateway gateway, CancellationToken cancellationToken) =>
    gateway.DownloadAsync(id, cancellationToken));
app.MapGet("/submissions/{id:guid}/report", (Guid id, SubmissionGateway gateway, CancellationToken cancellationToken) =>
    gateway.GetReportAsync(id, cancellationToken));
app.MapPost("/submissions/{id:guid}/analysis", (Guid id, SubmissionGateway gateway, CancellationToken cancellationToken) =>
    gateway.RetryAsync(id, cancellationToken));
app.MapGet("/assignments/{assignmentId}/reports", (
    string assignmentId, SubmissionGateway gateway, CancellationToken cancellationToken) =>
    gateway.SummarizeAsync(assignmentId, cancellationToken));

app.Run();
