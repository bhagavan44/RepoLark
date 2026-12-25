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
// An operation without an outcome in the log, from a run of the app that is over, was interrupted. The next run says so.
public sealed partial class OperationLog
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
    private readonly TaskCompletionSource<IReadOnlyList<OperationKind>> _interrupted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _alone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Held open for as long as this run lasts, which is how other runs know that it is not over.
    private FileStream? _running;

    public OperationLog(string folder, long limit = 256 * 1024, int files = 4)
    {
        (_folder, _limit, _files) = (folder, limit, files);
        _writing = Task.Run(WriteAsync);
    }

    // What earlier runs of the app had begun and did not see the end of.
    public Task<IReadOnlyList<OperationKind>> Interrupted => _interrupted.Task;

    // Whether no other run that has done anything was going on when this one started. False when nobody can tell.
    public Task<bool> Alone => _alone.Task;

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

    private byte[] Line(OperationEvent change) =>
        Line(_run, change.Id, change.Repository, change.Kind, change.State.ToString(), json =>
        {
            if (change.IsOver) json.WriteNumber("ms", (long)change.Elapsed.TotalMilliseconds);
            if (change.Cause != OperationCause.None) json.WriteString("cause", change.Cause.ToString());
            if (change.ExitCode is { } code) json.WriteNumber("exit", code);
        });

    private static byte[] Line(string run, long operation, int repository, OperationKind kind, string state, Action<Utf8JsonWriter>? more = null)
    {
        var line = new MemoryStream();
        using (var json = new Utf8JsonWriter(line))
        {
            json.WriteStartObject();
            json.WriteString("time", DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
            json.WriteString("run", run);
            json.WriteNumber("operation", operation);
            json.WriteNumber("repository", repository);
            json.WriteString("kind", kind.ToString());
            json.WriteString("state", state);
            more?.Invoke(json);
            json.WriteEndObject();
        }
        line.WriteByte((byte)'\n');
        return line.ToArray();
    }

    private async Task WriteAsync()
    {
        IReadOnlyList<OperationKind> interrupted = [];
        var others = true;
        try
        {
            interrupted = CloseInterrupted(out others);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
        }
        _alone.SetResult(!others);
        _interrupted.SetResult(interrupted);
        await foreach (var line in _lines.Reader.ReadAllAsync())
        {
            try
            {
                Directory.CreateDirectory(_folder);
                _running ??= Hold(_run, FileMode.OpenOrCreate);
                Append(line);
            }
            catch (Exception ex) when (IsFailure(ex))
            {
                // The log only helps to look into a problem. The next line tries again.
            }
        }
        _running?.Dispose();
    }

    private static bool IsFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException
        or NotSupportedException or System.Security.SecurityException;

    private string Name(int age) => Path.Combine(_folder, age == 0 ? "operations.log" : $"operations.{age}.log");

    private void Append(byte[] line)
    {
        var current = new FileInfo(Name(0));
        if (current.Exists && current.Length + line.Length > _limit)
        {
            // Moving over the oldest file removes it.
            for (var age = _files - 1; age > 0; age--)
                if (File.Exists(Name(age - 1))) File.Move(Name(age - 1), Name(age), overwrite: true);
        }
        using var file = new FileStream(Name(0), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
        // A crash can have cut the last line short.
        var torn = file.Length > 0 && file.Seek(-1, SeekOrigin.End) >= 0 && file.ReadByte() != '\n';
        file.Seek(0, SeekOrigin.End);
        if (torn) file.WriteByte((byte)'\n');
        file.Write(line);
    }
}
