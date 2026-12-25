namespace RepoLark.Core;

// A Git command that failed. Detail is what Git said, already stripped of credentials.
public class GitException(string message, string detail) : IOException(message)
{
    public string Detail { get; } = detail;
    // Null when Git did not run to its end.
    public int? ExitCode { get; init; }
}
