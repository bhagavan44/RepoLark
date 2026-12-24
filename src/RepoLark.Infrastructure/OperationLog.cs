using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// Diagnostics: one line of JSON for each step of an operation, in a few files of limited size. The line is built
// from numbers and fixed words only, before it is queued, so there is nothing in it to take out afterwards.
// Repositories are numbered from 1 in each run of the app. A hash of the path would let anyone with a guess check
// it, and the folder's name can say as much as the path.
public sealed class OperationLog
{
    // More than this waiting means the disk cannot keep up, and then lines are dropped.
    private const int Waiting = 1000;

    private readonly string _folder;
    private readonly long _limit;
    private readonly int _files;
    // Tells the runs of the app apart, as their numbers start again.
    private readonly string _run = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
    private readonly Channel<byte[]> _lines = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(Waiting) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private readonly Task _writing;

    public OperationLog(string folder, long limit = 256 * 1024, int files = 4)
    {
        (_folder, _limit, _files) = (folder, limit, files);
        _writing = Task.Run(WriteAsync);
    }

    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(JsonWorkspaceStore.DefaultPath)!, "logs");

    // Returns at once. What cannot be written is dropped.
    public void Record(OperationEvent change)
    {
        if (change.Progress != null || change.Canceling) return;
        _lines.Writer.TryWrite(Line(change));
    }

    // Writes what is waiting and stops.
    public Task CloseAsync()
    {
        _lines.Writer.TryComplete();
        return _writing;
    }

    private byte[] Line(OperationEvent change)
    {
        var line = new MemoryStream();
        using (var json = new Utf8JsonWriter(line))
        {
            json.WriteStartObject();
            json.WriteString("time", DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
            json.WriteString("run", _run);
            json.WriteNumber("operation", change.Id);
            json.WriteNumber("repository", change.Repository);
            json.WriteString("kind", change.Kind.ToString());
            json.WriteString("state", change.State.ToString());
            if (change.IsOver) json.WriteNumber("ms", (long)change.Elapsed.TotalMilliseconds);
            if (change.Cause != OperationCause.None) json.WriteString("cause", change.Cause.ToString());
            if (change.ExitCode is { } code) json.WriteNumber("exit", code);
            json.WriteEndObject();
        }
        line.WriteByte((byte)'\n');
        return line.ToArray();
    }

    private async Task WriteAsync()
    {
        await foreach (var line in _lines.Reader.ReadAllAsync())
        {
            try
            {
                Append(line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or System.Security.SecurityException)
            {
                // The log only helps to look into a problem. The next line tries again.
            }
        }
    }

    private string Name(int age) => Path.Combine(_folder, age == 0 ? "operations.log" : $"operations.{age}.log");

    private void Append(byte[] line)
    {
        Directory.CreateDirectory(_folder);
        var current = new FileInfo(Name(0));
        if (current.Exists && current.Length + line.Length > _limit)
        {
            // Moving over the oldest file removes it.
            for (var age = _files - 1; age > 0; age--)
                if (File.Exists(Name(age - 1))) File.Move(Name(age - 1), Name(age), overwrite: true);
        }
        using var file = new FileStream(Name(0), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        file.Write(line);
    }
}
