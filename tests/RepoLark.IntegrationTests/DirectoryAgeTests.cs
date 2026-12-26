using RepoLark.Infrastructure;
using Xunit;

namespace RepoLark.IntegrationTests;

public sealed class DirectoryAgeTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-age-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task ADirectoryKeepsItsAgeWhenItsFilesChangeOrItMoves()
    {
        var path = Path.Combine(_root.FullName, "Ünïcode folder");
        Assert.Equal(0, DirectoryAge.Of(path));
        Directory.CreateDirectory(path);
        var age = DirectoryAge.Of(path);
        Assert.NotEqual(0, age);

        // Far enough apart for file systems with coarse times.
        await Task.Delay(1100, TestContext.Current.CancellationToken);
        File.WriteAllText(Path.Combine(path, "index"), "one");
        Assert.Equal(age, DirectoryAge.Of(path));
        await Task.Delay(1100, TestContext.Current.CancellationToken);
        File.Delete(Path.Combine(path, "index"));
        Assert.Equal(age, DirectoryAge.Of(path));

        var moved = Path.Combine(_root.FullName, "moved");
        Directory.Move(path, moved);
        Assert.Equal(age, DirectoryAge.Of(moved));
        // Another one in its place is not the same. Windows can give it the time of the one before for some seconds.
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(path);
        Assert.NotEqual(age, DirectoryAge.Of(path));
    }
}
