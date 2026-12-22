namespace RepoLark.Core;

// A Git command that failed. Detail is what Git said, already stripped of credentials.
public sealed class GitException(string message, string detail) : IOException(message)
{
    public string Detail { get; } = detail;
}
