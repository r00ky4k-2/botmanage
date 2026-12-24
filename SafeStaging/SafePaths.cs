namespace BotManage.SafeStaging;

internal static class SafePaths
{
    internal static string Root(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("A local absolute path is required.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full == Path.GetPathRoot(full)) throw new InvalidDataException("A dedicated directory is required.");
        return full;
    }

    internal static bool Within(string root, string path) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
            + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal static void NoReparse(string path)
    {
        var full = Path.GetFullPath(path);
        for (string? p = full; p is not null; p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Reparse points are not permitted.");
    }

    // Only called for a freshly generated work/version directory. Never follow links.
    internal static void Cleanup(string root, string path)
    {
        try
        {
            if (!Within(root, path) || !Directory.Exists(path)) return;
            NoReparse(path);
            DeleteContents(path);
            Directory.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void DeleteContents(string path)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing to follow a reparse point.");
            if (Directory.Exists(entry)) { DeleteContents(entry); Directory.Delete(entry); }
            else File.Delete(entry);
        }
    }
}
