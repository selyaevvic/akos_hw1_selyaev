using System.Net.Http.Headers;
using VyshBuild.Contracts;

namespace VyshBuild.Gateway;

internal sealed class SubmissionGateway(IHttpClientFactory clients)
{
    private readonly ServiceClient _store = new(clients, "Store");
    private readonly ServiceClient _analysis = new(clients, "Analyze");

    public async Task<IResult> SubmitAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var (upload, error) = await SubmissionUpload.ReadAsync(request, cancellationToken);
        if (error is not null)
            return error;

        var id = Guid.NewGuid();
        Submission submission;
        try
        {
            submission = await SaveAsync(id, upload!, cancellationToken);
        }
        catch (DependencyException failure)
        {
            failure.SubmissionId = id;
            throw;
        }

        var report = await AnalyzeAsync(submission, cancellationToken);
        return Results.Created($"/submissions/{id}", new SubmissionResult(submission, report));
    }

    public async Task<IResult> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var submission = await GetSubmissionAsync(id, cancellationToken);
        return submission is null ? MissingSubmission() : Results.Ok(submission);
    }

    public async Task<IResult> DownloadAsync(Guid id, CancellationToken cancellationToken)
    {
        var submission = await GetSubmissionAsync(id, cancellationToken);
        if (submission is null)
            return MissingSubmission();

        var bytes = await _store.ReadBytesAsync($"/submissions/{id}/artifact", cancellationToken);
        return Results.File(bytes!, "application/octet-stream", submission.FileName);
    }

    public async Task<IResult> RetryAsync(Guid id, CancellationToken cancellationToken)
    {
        var submission = await GetSubmissionAsync(id, cancellationToken);
        if (submission is null)
            return MissingSubmission();

        var report = await AnalyzeAsync(submission, cancellationToken);
        return Results.Ok(new SubmissionResult(submission, report));
    }

    public async Task<IResult> GetReportAsync(Guid id, CancellationToken cancellationToken)
    {
        var report = await _analysis.GetJsonAsync<BuildReport>($"/reports/{id}", cancellationToken, allowMissing: true);
        return report is null
            ? Results.Problem(statusCode: 404, title: "Отчёт ещё не создан или сдача не существует.")
            : Results.Ok(report);
    }

    public async Task<IResult> SummarizeAsync(string assignmentId, CancellationToken cancellationToken)
    {
        var key = SubmissionUpload.NormalizeAssignment(assignmentId);
        if (key is null)
            return Results.Problem(statusCode: 400, title: "Некорректный идентификатор задания.");

        var submissionsTask = _store.GetJsonAsync<Submission[]>($"/assignments/{key}/submissions", cancellationToken);
        var reportsTask = _analysis.GetJsonAsync<BuildReport[]>($"/assignments/{key}/reports", cancellationToken);
        await Task.WhenAll(submissionsTask, reportsTask);

        var reports = (await reportsTask)!.ToDictionary(report => report.SubmissionId);
        var results = (await submissionsTask)!
            .OrderByDescending(submission => submission.SubmittedAt)
            .ThenBy(submission => submission.Id)
            .Select(submission => new SubmissionResult(submission, reports.GetValueOrDefault(submission.Id)))
            .ToArray();

        return Results.Ok(new AssignmentSummary(key, results.Length,
            results.Count(result => result.Successful == true),
            results.Count(result => result.Successful == false),
            results.Count(result => result.Successful is null),
            results));
    }

    private async Task<Submission> SaveAsync(Guid id, SubmissionUpload upload, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/submissions/{id}");
        var form = new MultipartFormDataContent();
        request.Content = form;
        form.Add(new StringContent(upload.Student), "student");
        form.Add(new StringContent(upload.AssignmentId), "assignmentId");

        var file = new StreamContent(upload.File.OpenReadStream());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        // The name is encoded explicitly so Unicode survives the hop through multipart headers.
        file.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = "file",
            FileNameStar = upload.FileName
        };
        form.Add(file);

        return (await _store.ReadJsonAsync<Submission>(request, cancellationToken))!;
    }

    private async Task<BuildReport> AnalyzeAsync(Submission submission, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/reports")
        {
            Content = JsonContent.Create(submission)
        };
        try
        {
            return (await _analysis.ReadJsonAsync<BuildReport>(request, cancellationToken))!;
        }
        catch (DependencyException error)
        {
            error.SubmissionId = submission.Id;
            error.SubmissionSaved = true;
            throw;
        }
    }

    private Task<Submission?> GetSubmissionAsync(Guid id, CancellationToken cancellationToken) =>
        _store.GetJsonAsync<Submission>($"/submissions/{id}", cancellationToken, allowMissing: true);

    private static IResult MissingSubmission() => Results.Problem(statusCode: 404, title: "Сдача не найдена.");
}
