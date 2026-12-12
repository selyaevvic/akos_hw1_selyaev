using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace VyshBuild.Contracts;

public sealed partial record SubmissionUpload(string Student, string AssignmentId, string FileName, IFormFile File)
{
    public const long MaxFileBytes = 10 * 1024 * 1024;
    public const long MaxRequestBytes = MaxFileBytes + 64 * 1024;

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,63}\z")]
    private static partial Regex AssignmentPattern();

    public static string? NormalizeAssignment(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed is not null && AssignmentPattern().IsMatch(trimmed) ? trimmed.ToLowerInvariant() : null;
    }

    public static async Task<(SubmissionUpload? Upload, IResult? Error)> ReadAsync(
        HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) != true
            || !request.HasFormContentType)
            return (null, Results.Problem(statusCode: 415, title: "Ожидается multipart/form-data."));
        if (request.ContentLength > MaxRequestBytes)
            return (null, TooLarge());

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(cancellationToken);
        }
        catch (BadHttpRequestException error) when (error.StatusCode == 413)
        {
            return (null, TooLarge());
        }
        catch (InvalidDataException)
        {
            return (null, Results.Problem(statusCode: 400, title: "Некорректная multipart-форма."));
        }

        var student = form["student"].ToString().Trim();
        var assignment = NormalizeAssignment(form["assignmentId"]);
        if (form["student"].Count != 1 || student.Length is < 1 or > 120 || student.Any(char.IsControl))
            return (null, Results.Problem(statusCode: 400, title: "Укажите имя студента длиной до 120 символов."));
        if (form["assignmentId"].Count != 1 || assignment is null)
            return (null, Results.Problem(statusCode: 400,
                title: "Укажите assignmentId длиной до 64 символов из букв A–Z, цифр, точки, дефиса и подчёркивания."));
        if (form.Files.Count != 1 || form.Files.GetFile("file") is not { } file)
            return (null, Results.Problem(statusCode: 400, title: "Приложите один файл в поле file."));
        if (file.Length > MaxFileBytes)
            return (null, TooLarge());

        var name = file.FileName.Replace('\\', '/').Split('/')[^1];
        if (name.Length is < 1 or > 200 || name is "." or ".." || name.Any(char.IsControl))
            return (null, Results.Problem(statusCode: 400, title: "Некорректное имя файла."));

        return (new SubmissionUpload(student, assignment, name, file), null);
    }

    private static IResult TooLarge() =>
        Results.Problem(statusCode: 413, title: "Максимальный размер файла — 10 МиБ.");
}
