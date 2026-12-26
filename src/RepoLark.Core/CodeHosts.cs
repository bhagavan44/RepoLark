using System.Globalization;
using System.Text;

namespace RepoLark.Core;

// A token for the API of a host. It is only ever handed to that host and to the credential vault of the system, so
// nothing that prints or logs this object shows it.
public sealed class HostToken
{
    // Longer than any token GitHub or Azure DevOps gives out, and short enough for every vault.
    private const int Longest = 1024;

    private readonly string _value;
    private HostToken(string value) => _value = value;

    // Null when it cannot be a token: it goes into a header, where a line break or a space would end it.
    public static HostToken? Parse(string? typed) =>
        typed?.Trim() is { Length: > 0 and <= Longest } value && value.All(c => c is > ' ' and < (char)127) ? new(value) : null;

    public string Reveal() => _value;

    // For text that a host sent, which could repeat what it was given.
    public string RemoveFrom(string text) => text.Replace(_value, "…", StringComparison.Ordinal);

    public override string ToString() => "(token)";
}

// Who is signed in to a host. It holds no secret. One account for each host, and on Azure DevOps for each organization,
// whose host reads dev.azure.com/organization.
public sealed record HostAccount(HostType Type, string Host, string Login);

// Equal when the entries are, so two readings of the same settings are equal.
public sealed class HostAccountList(IEnumerable<HostAccount>? accounts = null) : IReadOnlyList<HostAccount>, IEquatable<HostAccountList>
{
    private readonly HostAccount[] _accounts = accounts?.ToArray() ?? [];

    public int Count => _accounts.Length;
    public HostAccount this[int index] => _accounts[index];
    public IEnumerator<HostAccount> GetEnumerator() => ((IEnumerable<HostAccount>)_accounts).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _accounts.GetEnumerator();
    public bool Equals(HostAccountList? other) => other != null && _accounts.SequenceEqual(other._accounts);
    public override bool Equals(object? obj) => Equals(obj as HostAccountList);
    public override int GetHashCode() => _accounts.Length;
}

// What a host said about a token: whose it is, when it ends, and some of the repositories it lists. More says that
// there are others. Repositories is null when the host does not tell.
public sealed record HostAccess(HostAccount Account, DateTimeOffset? Expires, IReadOnlyList<string>? Repositories, bool More);

// The credential vault of the system. Each of these can wait for the user to unlock it.
public interface ITokenVault
{
    // As the system calls it.
    string Name { get; }
    // Throw VaultException when there is no vault or it refuses. Read gives null when it holds nothing for the account.
    Task<HostToken?> ReadAsync(HostAccount account);
    Task SaveAsync(HostAccount account, HostToken token);
    // Also when there was nothing to delete.
    Task DeleteAsync(HostAccount account);
}

public sealed class VaultException(string message) : IOException(message);

public enum HostProblem
{
    // The token is wrong, has expired or was revoked.
    SignIn,
    // The organization wants the token approved for its single sign-on.
    SingleSignOn,
    Forbidden, NotFound, RateLimited,
    // The host understood the request and turned it down. Said is its reason.
    Refused,
    // It answered with another address, which is not followed.
    Moved,
    Offline,
    // No secure connection could be made, as with a certificate this computer does not trust.
    Insecure,
    // It took too long, or failed itself.
    Unavailable,
    Unreadable
}

// A request to a host that failed. The message is RepoLark's own. Said is what the host said, made safe to show.
public sealed class HostException(HostType type, HostProblem problem, string? said = null) : IOException(Describe(type, problem))
{
    public HostProblem Problem { get; } = problem;
    public string? Said { get; } = said;
    // When a used up limit starts again.
    public DateTimeOffset? RetryAt { get; init; }
    // The request reached the host, or can have, so what it asked for can have happened all the same.
    public bool MayHaveHappened { get; init; }

    private static string Describe(HostType type, HostProblem problem)
    {
        var name = RemoteHost.Name(type);
        return problem switch
        {
            HostProblem.SignIn => $"{name} did not accept the token. It has expired, was revoked or is not here any more. Sign in again.",
            HostProblem.SingleSignOn => $"The organization uses single sign-on and has not been told to accept this token. Authorize the token on {name}, then try again.",
            HostProblem.Forbidden => $"{name} did not allow this. The token can lack a permission, or the organization can block it.",
            HostProblem.NotFound => $"{name} finds nothing there for this account. The repository may not exist, or the token may not be allowed to see it.",
            HostProblem.RateLimited => $"{name} takes no more requests from this account for now.",
            HostProblem.Refused => $"{name} refused the request.",
            HostProblem.Moved => $"{name} answered with another address, which RepoLark did not follow. The repository may have moved.",
            HostProblem.Offline => $"{name} cannot be reached. Everything else in RepoLark works without it.",
            HostProblem.Insecure => $"RepoLark could not make a secure connection to {name}.",
            HostProblem.Unavailable => $"{name} did not answer in time or has a problem of its own. Try again later.",
            _ => $"The answer from {name} could not be read."
        };
    }
}

// Text from a host is anyone's: it is shown as plain text, on one line, and nothing in it changes how the rest reads.
public static class HostText
{
    public static string Line(string? text, int longest = 256)
    {
        var line = new StringBuilder();
        var gap = false;
        foreach (var rune in (text ?? "").EnumerateRunes())
        {
            var kind = Rune.GetUnicodeCategory(rune);
            // Marks that hide themselves or turn the direction of text around. The joiner in an emoji is harmless.
            if (kind == UnicodeCategory.Format && rune.Value != 0x200D) continue;
            if (Rune.IsWhiteSpace(rune) || kind is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                gap = line.Length > 0;
                continue;
            }
            if (line.Length + rune.Utf16SequenceLength + (gap ? 1 : 0) > longest) return line.Append('…').ToString();
            if (gap) line.Append(' ');
            gap = false;
            line.Append(rune.ToString());
        }
        return line.ToString();
    }
}
