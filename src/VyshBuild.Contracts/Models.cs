namespace VyshBuild.Contracts;

public sealed record Submission(
    Guid Id, string Student, string AssignmentId, string FileName, long Size, DateTimeOffset SubmittedAt);

public sealed record BuildCheck(string Name, bool Passed, string Detail);

public sealed record BuildReport(
    Guid SubmissionId, string AssignmentId, DateTimeOffset CheckedAt, IReadOnlyList<BuildCheck> Checks)
{
    public bool Successful => Checks.All(check => check.Passed);
    public string Status => Successful ? "passed" : "failed";
}

public sealed record SubmissionResult(Submission Submission, BuildReport? Report)
{
    public string Status => Report?.Status ?? "pending";
    public bool? Successful => Report?.Successful;
}

public sealed record AssignmentSummary(
    string AssignmentId, int Total, int Passed, int Failed, int Pending, IReadOnlyList<SubmissionResult> Results);
