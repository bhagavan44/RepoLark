namespace RepoLark.Core;

public sealed record Hook(string Name, string Text);

// What the trust prompt says about a folder, read from its files before Git runs in it.
// Unread says why something may be missing.
public sealed record TrustPreview(bool IsRepository, string? Remote, IReadOnlyList<Hook> Hooks, string? Unread);
