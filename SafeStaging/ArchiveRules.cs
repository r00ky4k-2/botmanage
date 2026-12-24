using System.IO.Compression;
using System.Text;

namespace BotManage.SafeStaging;

internal static class ArchiveRules
{
    internal const long MaxArchive = 16L * 1024 * 1024;
    private const long MaxEntry = 8L * 1024 * 1024;
    private const long MaxExpanded = 32L * 1024 * 1024;
    private const int MaxFiles = 128;

    internal static void Extract(Stream source, string destination)
    {
        using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count is < 1 or > MaxFiles) throw new InvalidDataException("Invalid entry count.");
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        var entries = new List<(ZipArchiveEntry Entry, string[] Parts)>();
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (string.IsNullOrEmpty(name) || name.Length > 240 || name.Contains('\\') || name.Contains(':')
                || name.Contains('\uFFFD') || !name.IsNormalized(NormalizationForm.FormC))
                throw new InvalidDataException("Invalid archive path.");
            var parts = name.Split('/');
            if (parts.Length > 12 || parts.Any(InvalidPart)) throw new InvalidDataException("Invalid archive path.");
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if ((unixType != 0 && unixType != 0x8000) || (entry.ExternalAttributes & 0x410) != 0)
                throw new InvalidDataException("Only regular files are permitted.");
            if (entry.Length < 0 || entry.Length > MaxEntry || entry.CompressedLength < 0 || entry.CompressedLength > MaxArchive
                || (entry.Length > 1024 && (entry.CompressedLength == 0 || entry.Length > entry.CompressedLength * 100)))
                throw new InvalidDataException("Archive expansion limit exceeded.");
            total += entry.Length;
            if (total > MaxExpanded) throw new InvalidDataException("Archive expansion limit exceeded.");
            var prefix = "";
            for (int i = 0; i < parts.Length - 1; i++)
            {
                prefix = prefix.Length == 0 ? parts[i] : prefix + "/" + parts[i];
                if (files.Contains(prefix)) throw new InvalidDataException("Path collision.");
                if (dirs.TryGetValue(prefix, out var previous) && previous != prefix)
                    throw new InvalidDataException("Path casing collision.");
                dirs[prefix] = prefix;
            }
            if (dirs.ContainsKey(name) || !files.Add(name)) throw new InvalidDataException("Duplicate archive path.");
            entries.Add((entry, parts));
        }
        Directory.CreateDirectory(destination);
        SafePaths.NoReparse(destination);
        var buffer = new byte[81920];
        foreach (var (entry, parts) in entries)
        {
            var path = destination;
            foreach (var part in parts) path = Path.Combine(path, part);
            path = Path.GetFullPath(path);
            if (!SafePaths.Within(destination, path)) throw new InvalidDataException("Path escaped staging.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            SafePaths.NoReparse(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            long written = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                written += read;
                if (written > entry.Length) throw new InvalidDataException("Archive length mismatch.");
                output.Write(buffer, 0, read);
            }
            if (written != entry.Length) throw new InvalidDataException("Archive length mismatch.");
            output.Flush(true);
        }
    }

    private static bool InvalidPart(string part)
    {
        if (part.Length is < 1 or > 120 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.')
            || part.Any(c => char.IsControl(c) || "<>\"|?*".Contains(c))) return true;
        var stem = part.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] is >= '1' and <= '9');
    }
}
