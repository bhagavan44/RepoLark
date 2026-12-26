namespace RepoLark.Core;

// Azure DevOps. An organization is reached at dev.azure.com/organization and also at organization.visualstudio.com, which
// are one place, so both are kept as the first. A token belongs to an organization, and so does an account here.
// Azure DevOps Server, on a host of one's own, is not supported.
public sealed partial record HostedRepository
{
    public const string AzureHost = "dev.azure.com";

    // What an account is for. Two organizations are two accounts.
    public string AccountHost => Type == HostType.AzureDevOps ? $"{Host}/{Path.Split('/')[0].ToLowerInvariant()}" : Host;

    // What the host takes in a description.
    public int LongestDescription => Type == HostType.AzureDevOps ? 4000 : 65536;

    // A run of a pipeline, by its number.
    public Uri? BuildPage(int build) => Type == HostType.AzureDevOps ? new($"https://{Host}/{Escaped(0..2)}/_build/results?buildId={build}") : null;

    // Null unless nothing in the names could lead anywhere else or read as something else.
    public static HostedRepository? Azure(string? organization, string? project, string? name) =>
        IsOrganization(organization) && Plain(project) && Plain(name) ? new(HostType.AzureDevOps, AzureHost, $"{organization}/{project}/{name}") : null;

    // The host of an account, from the name of an organization or any address in it. Null when it is neither.
    public static string? AzureAccount(string typed)
    {
        typed = typed.Trim();
        if (IsOrganization(typed)) return $"{AzureHost}/{typed.ToLowerInvariant()}";
        if (typed.Contains('@') && !typed.Contains("://")) return Azure(WebRemote.FromUrl(typed))?.AccountHost;
        if (!Uri.TryCreate(typed.Contains("://") ? typed : "https://" + typed, UriKind.Absolute, out var address) || !address.IsDefaultPort) return null;
        var organization = address.Host == AzureHost ? address.AbsolutePath.Split('/')[1]
            : address.Host is "ssh.dev.azure.com" or "vs-ssh.visualstudio.com" ? Azure(WebRemote.FromUrl(typed))?.Path.Split('/')[0]
            : address.Host.EndsWith(".visualstudio.com", StringComparison.Ordinal) ? address.Host[..^".visualstudio.com".Length] : null;
        return IsOrganization(organization) ? $"{AzureHost}/{organization!.ToLowerInvariant()}" : null;
    }

    public static bool IsAzureAccount(string host) =>
        host.Split('/') is [AzureHost, var organization] && IsOrganization(organization) && organization == organization.ToLowerInvariant();

    private static bool IsOrganization(string? name) => name is { Length: > 0 and <= 50 } && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
        && name[0] != '-' && name[^1] != '-';

    // Projects and repositories have names with spaces and in any script.
    private static bool Plain(string? name) => name is { Length: > 0 and <= 256 } && name is not ("." or "..")
        && name.IndexOfAny(['/', '\\', '?', '#', ':', '*', '<', '>', '|', '"']) < 0 && HostText.Line(name) == name;

    private string Escaped(Range parts) => string.Join('/', Path.Split('/')[parts].Select(Uri.EscapeDataString));

    private static HostedRepository? Azure(WebRemote? remote)
    {
        if (remote == null) return null;
        var parts = remote.Path.Split('/');
        if (remote.Host is "ssh.dev.azure.com" or "vs-ssh.visualstudio.com")
            return parts is ["v3", var owner, var folder, var repository] ? Azure(owner, folder, repository) : null;
        string? organization;
        if (remote.Host == AzureHost) (organization, parts) = (parts[0], parts[1..]);
        else
        {
            organization = remote.Host.EndsWith(".visualstudio.com", StringComparison.Ordinal) ? remote.Host[..^".visualstudio.com".Length] : null;
            // Older addresses name the one collection there is.
            if (parts[0].Equals("DefaultCollection", StringComparison.OrdinalIgnoreCase)) parts = parts[1..];
        }
        return parts switch
        {
            // The project is left out when the repository has its name.
            ["_git", var name] => Azure(organization, name, name),
            [var project, "_git", var name] => Azure(organization, project, name),
            // Ways to clone the same repository.
            ["_git", "_full" or "_optimized", var name] => Azure(organization, name, name),
            [var project, "_git", "_full" or "_optimized", var name] => Azure(organization, project, name),
            _ => null
        };
    }
}
