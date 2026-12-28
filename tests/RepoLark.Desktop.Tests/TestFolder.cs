using System.Diagnostics;

namespace RepoLark.Desktop.Tests;

internal static class TestFolder
{
    // A closed window kills its Git processes without waiting for them to exit. Until they have,
    // Windows refuses to delete the folder they were started in.
    public static void Delete(DirectoryInfo root)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                // Git objects can be read-only on Windows.
                if (OperatingSystem.IsWindows())
                {
                    foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories))
                        if (file.IsReadOnly) file.IsReadOnly = false;
                }
                root.Delete(recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && waited.Elapsed < TimeSpan.FromSeconds(10))
            {
                Thread.Sleep(100);
            }
        }
    }
}
