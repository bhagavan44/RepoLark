using System.Globalization;
using System.Text;

namespace RepoLark.Core;

// What Git holds in place of a file that Git LFS stores: which content it is, and how long.
public sealed record LfsPointer(string Oid, long Size)
{
    // Git LFS itself takes nothing longer for a pointer.
    public const int MaxLength = 1024;
    public const string FirstLine = "version https://git-lfs.github.com/spec/v1";

    public string ShortOid => Oid[..8];

    // Exactly the three lines that Git LFS writes. Anything else, however close, is a file of its own and gives null.
    public static LfsPointer? Parse(ReadOnlySpan<byte> content)
    {
        if (content.Length is 0 or >= MaxLength || content.ContainsAnyExceptInRange((byte)'\n', (byte)'~')) return null;
        if (Encoding.ASCII.GetString(content).Split('\n') is not [FirstLine, var oid, var size, ""]) return null;
        const string oidKey = "oid sha256:", sizeKey = "size ";
        if (!oid.StartsWith(oidKey, StringComparison.Ordinal) || !size.StartsWith(sizeKey, StringComparison.Ordinal)) return null;
        var (id, digits) = (oid[oidKey.Length..], size[sizeKey.Length..]);
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigitLower)) return null;
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var length)
            && (digits.Length == 1 || digits[0] != '0') ? new(id, length) : null;
    }
}
