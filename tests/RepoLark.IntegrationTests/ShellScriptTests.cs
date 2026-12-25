using System.Diagnostics;

namespace RepoLark.IntegrationTests;

public sealed class ShellScriptTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-script-");

    public void Dispose() => _root.Delete(recursive: true);

    // Writing the file in this process instead fails here nearly every time with "Text file busy".
    [Fact]
    public void AScriptRunsAtOnceWhileOtherProcessesStart()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Runs shell scripts by themselves.");
        Parallel.For(0, 200, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var path = Path.Combine(_root.FullName, $"run-{i}");
            ShellScript.Write(path, "exit 7");
            using var script = Process.Start(new ProcessStartInfo(path))!;
            script.WaitForExit();
            Assert.Equal(7, script.ExitCode);
        });
    }
}
