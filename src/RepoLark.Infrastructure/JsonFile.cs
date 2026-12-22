namespace RepoLark.Infrastructure;

internal static class JsonFile
{
    // The next save replaces the file, so leave a copy the user can recover it from.
    public static void KeepDamaged(string path)
    {
        try
        {
            File.Copy(path, path + ".damaged", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // Replaces the file in one move, so a crash cannot leave half of it behind.
    public static void Replace(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = path + ".tmp";
        File.WriteAllBytes(pending, content);
        File.Move(pending, path, overwrite: true);
    }
}
