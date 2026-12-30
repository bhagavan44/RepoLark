namespace RepoLark.Core;

// Opens a trusted repository, or a file in it, in the programs of this computer. A path is relative to the
// repository, as Git writes it. Each method throws IOException with a message for the user.
public interface IDesktopTools
{
    // Opens the file to be edited. It is never run.
    Task EditAsync(Repository trustedRoot, string path);

    // Shows the file, or with no path the repository, in the file manager. Returns what to tell the user when
    // something else was shown, and otherwise null.
    Task<string?> RevealAsync(Repository trustedRoot, string? path);

    // Opens a terminal in the repository folder.
    Task OpenTerminalAsync(Repository trustedRoot);

    Task OpenVsCodeAsync(Repository trustedRoot);
}

// One program to start. Its arguments are passed separately, never through a shell.
public sealed record ProgramStart(string Program, params string[] Arguments)
{
    public string WorkingDirectory { get; init; } = "";
    // A command line written out, only for a program that does not read an argument list. It replaces Arguments.
    public string? CommandLine { get; init; }
    // Lets Windows choose what to do with Program, such as "edit" for a file.
    public bool UseShell { get; init; }
    public string? Verb { get; init; }
}

public interface IProgramLauncher
{
    // The full path of a program, or null when this computer does not have it.
    string? Find(string program);

    // Throws Win32Exception when it cannot be started.
    void Start(ProgramStart start);

    // Runs a program to its end and returns what it printed.
    string Read(ProgramStart start);
}

public interface IRemoteAddressReader
{
    // The address of the upstream's remote, else origin, else the only remote, as Git would reach it. Null when
    // there is none to choose. It can hold a password, so it is not to be shown or logged.
    Task<string?> RemoteAddressAsync(Repository trustedRoot, CancellationToken token);
}
