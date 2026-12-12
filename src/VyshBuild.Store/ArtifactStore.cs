using System.Text.Json;
using VyshBuild.Contracts;

namespace VyshBuild.Store;

internal sealed class ArtifactStore
{
    private readonly string _submissions;
    private readonly string _staging;

    public ArtifactStore(string root)
    {
        _submissions = Directory.CreateDirectory(Path.Combine(root, "submissions")).FullName;
        _staging = Directory.CreateDirectory(Path.Combine(root, "staging")).FullName;
    }

    public string ArtifactPath(Guid id) => Path.Combine(_submissions, id.ToString("N"), "artifact");

    public async Task<Submission?> SaveAsync(Guid id, SubmissionUpload upload, CancellationToken cancellationToken)
    {
        var target = Path.Combine(_submissions, id.ToString("N"));
        if (Directory.Exists(target))
            return null;

        var temporary = Directory.CreateDirectory(Path.Combine(_staging, Guid.NewGuid().ToString("N"))).FullName;
        var submission = new Submission(id, upload.Student, upload.AssignmentId, upload.FileName,
            upload.File.Length, DateTimeOffset.UtcNow);
        try
        {
            await using (var file = File.Create(Path.Combine(temporary, "artifact")))
                await upload.File.CopyToAsync(file, cancellationToken);

            await using (var metadata = File.Create(Path.Combine(temporary, "submission.json")))
                await JsonSerializer.SerializeAsync(metadata, submission, cancellationToken: cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Directory.Move(temporary, target);
                return submission;
            }
            catch (IOException) when (Directory.Exists(target))
            {
                return null;
            }
        }
        finally
        {
            if (Directory.Exists(temporary))
                Directory.Delete(temporary, recursive: true);
        }
    }

    public async Task<Submission?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_submissions, id.ToString("N"), "submission.json");
        if (!File.Exists(path))
            return null;

        await using var metadata = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<Submission>(metadata, cancellationToken: cancellationToken);
    }

    public async Task<IReadOnlyList<Submission>> ListAsync(string assignmentId, CancellationToken cancellationToken)
    {
        var submissions = new List<Submission>();
        foreach (var directory in Directory.EnumerateDirectories(_submissions))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Guid.TryParseExact(Path.GetFileName(directory), "N", out var id)
                && await FindAsync(id, cancellationToken) is { } submission
                && submission.AssignmentId == assignmentId)
                submissions.Add(submission);
        }

        return submissions;
    }
}
