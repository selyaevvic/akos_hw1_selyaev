using System.Text.Json;
using VyshBuild.Contracts;

namespace VyshBuild.Analysis;

internal sealed class ReportStore(string root)
{
    private readonly string _root = Directory.CreateDirectory(root).FullName;

    public async Task<BuildReport?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var path = PathFor(id);
        if (!File.Exists(path))
            return null;

        await using var saved = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<BuildReport>(saved, cancellationToken: cancellationToken);
    }

    public async Task<BuildReport> SaveAsync(BuildReport report, CancellationToken cancellationToken)
    {
        var target = PathFor(report.SubmissionId);
        var temporary = Path.Combine(_root, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var file = File.Create(temporary))
                await JsonSerializer.SerializeAsync(file, report, cancellationToken: cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(temporary, target);
                return report;
            }
            catch (IOException) when (File.Exists(target))
            {
                return (await FindAsync(report.SubmissionId, cancellationToken))!;
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public async Task<IReadOnlyList<BuildReport>> ListAsync(string assignmentId, CancellationToken cancellationToken)
    {
        var reports = new List<BuildReport>();
        foreach (var path in Directory.EnumerateFiles(_root, "*.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)
                && await FindAsync(id, cancellationToken) is { } report
                && report.AssignmentId == assignmentId)
                reports.Add(report);
        }

        return reports;
    }

    private string PathFor(Guid id) => Path.Combine(_root, $"{id:N}.json");
}
