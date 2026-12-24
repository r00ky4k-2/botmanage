using System.Security.Cryptography;

namespace BotManage.PublisherTools;

public static class KeyFiles
{
    // Reject Git worktrees and reparse points. The owner must use a protected,
    // access-controlled directory on an offline machine.
    public static string OutsideGit(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("An absolute path is required.");
        var full = Path.GetFullPath(path);
        if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Reparse points are not allowed.");
        var dir = new DirectoryInfo(Path.GetDirectoryName(full) ?? throw new InvalidDataException("Invalid path."));
        if (!dir.Exists) throw new DirectoryNotFoundException();
        for (DirectoryInfo? current = dir; current is not null; current = current.Parent)
        {
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0
                || File.Exists(Path.Combine(current.FullName, ".git"))
                || Directory.Exists(Path.Combine(current.FullName, ".git")))
                throw new InvalidDataException("Use a protected directory outside Git worktrees.");
        }
        return full;
    }

    public static void Generate(string privatePath, string publicPath, char[] password)
    {
        RequirePassword(password);
        var priv = OutsideGit(privatePath);
        var pub = OutsideGit(publicPath);
        if (string.Equals(priv, pub, StringComparison.OrdinalIgnoreCase) || File.Exists(priv) || File.Exists(pub))
            throw new IOException("Output already exists.");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var encrypted = key.ExportEncryptedPkcs8PrivateKey(password,
            new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
        try
        {
            WriteNew(priv, encrypted, true);
            WriteNew(pub, key.ExportSubjectPublicKeyInfo(), false);
        }
        finally { CryptographicOperations.ZeroMemory(encrypted); }
    }

    public static ECDsa OpenPrivate(string path, char[] password)
    {
        RequirePassword(password);
        var bytes = ReadLimited(OutsideGit(path), 16_384);
        var key = ECDsa.Create();
        try
        {
            key.ImportEncryptedPkcs8PrivateKey(password, bytes, out var consumed);
            if (consumed != bytes.Length || key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
                throw new CryptographicException("Invalid private key.");
            return key;
        }
        catch { key.Dispose(); throw; }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static byte[] ReadPublic(string path)
    {
        var bytes = ReadLimited(OutsideGit(path), 4096);
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(bytes, out var consumed);
        if (consumed != bytes.Length || key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
            throw new CryptographicException("Invalid public key.");
        return bytes;
    }

    public static void WriteNew(string path, byte[] bytes, bool privateFile = false)
    {
        var full = OutsideGit(path);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (privateFile && !OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(full, options);
        stream.Write(bytes);
        stream.Flush(true);
    }

    private static byte[] ReadLimited(string path, int max)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 || stream.Length > max) throw new InvalidDataException("Invalid key file size.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static void RequirePassword(char[] password)
    {
        if (password.Length is < 14 or > 1024) throw new InvalidDataException("Password length must be 14–1024 characters.");
    }
}
