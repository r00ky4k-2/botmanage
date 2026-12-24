using System.Security.Cryptography;
using System.Text.Json;
using BotManage.UpdateVerification;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("SafeStaging.Tests")]

namespace BotManage.SafeStaging;

public sealed record InstalledStatus(string HighWater, string? ActiveDirectory);
internal sealed record InstallState(string HighWater, string? ActiveId);
internal enum StagePoint { AfterExtract, AfterMove, BeforeCommit }

/// <summary>Stages signed ZIP bytes into a dedicated user-owned directory. Never launches files.</summary>
public sealed class StageInstaller
{
    private readonly string root;
    private readonly ManifestVerifier verifier;
    private readonly Action<StagePoint>? fault;
    private string StatePath => Path.Combine(root, "state.dpapi");
    private string LockPath => Path.Combine(root, "install.lock");
    private string Versions => Path.Combine(root, "versions");

    public StageInstaller(string root) : this(root, new ManifestVerifier(), null) { }
    internal StageInstaller(string root, ManifestVerifier verifier, Action<StagePoint>? fault = null)
    {
        this.root = SafePaths.Root(root);
        this.verifier = verifier;
        this.fault = fault;
    }

    // Explicit, one-time bootstrap. Never call automatically when state is missing.
    public static void Initialize(string path, string trustedInitialVersion)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows DPAPI is required.");
        ReleaseVersion.Parse(trustedInitialVersion);
        var root = SafePaths.Root(path);
        SafePaths.NoReparse(root);
        var parent = Path.GetDirectoryName(root) ?? throw new InvalidDataException("Invalid root.");
        if (!Directory.Exists(parent) || Directory.Exists(root) || File.Exists(root))
            throw new IOException("Bootstrap requires a new dedicated directory.");
        Directory.CreateDirectory(root);
        SafePaths.NoReparse(root);
        Directory.CreateDirectory(Path.Combine(root, "versions"));
        using (var locked = new FileStream(Path.Combine(root, "install.lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            locked.Flush(true);
        var bytes = ProtectedState.Seal(JsonSerializer.SerializeToUtf8Bytes(new InstallState(trustedInitialVersion, null)));
        WriteNew(Path.Combine(root, "state.dpapi"), bytes);
    }

    public InstalledStatus Status()
    {
        using var locked = Acquire();
        var state = ReadState();
        return new(state.HighWater, ActivePath(state));
    }

    public InstalledStatus Install(byte[] manifest, byte[] signature, Stream package)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(package);
        using var locked = Acquire();
        var old = ReadState();
        var id = Guid.NewGuid().ToString("N");
        var work = Path.Combine(root, ".work-" + id);
        var target = Path.Combine(Versions, id);
        var next = Path.Combine(root, ".state-" + id);
        bool workCreated = false, moved = false, committed = false, nextCreated = false;
        try
        {
            if (Directory.Exists(work) || Directory.Exists(target) || File.Exists(next)) throw new IOException("Staging collision.");
            Directory.CreateDirectory(work);
            workCreated = true;
            SafePaths.NoReparse(work);
            var spool = Path.Combine(work, "archive");
            using var archive = new FileStream(spool, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            var buffer = new byte[81920];
            long size = 0;
            int read;
            while ((read = package.Read(buffer, 0, buffer.Length)) != 0)
            {
                size += read;
                if (size > ArchiveRules.MaxArchive) throw new InvalidDataException("Archive is too large.");
                archive.Write(buffer, 0, read);
            }
            archive.Flush(true);
            archive.Position = 0;
            // Verification consumes the same exclusive staged file later used for extraction.
            var verified = verifier.Verify(manifest, signature, archive, old.HighWater, old.HighWater);
            archive.Position = 0;
            var payload = Path.Combine(work, "payload");
            ArchiveRules.Extract(archive, payload);
            fault?.Invoke(StagePoint.AfterExtract);
            SafePaths.NoReparse(Versions);
            Directory.Move(payload, target);
            moved = true;
            fault?.Invoke(StagePoint.AfterMove);
            var stateBytes = ProtectedState.Seal(JsonSerializer.SerializeToUtf8Bytes(new InstallState(verified.Version, id)));
            WriteNew(next, stateBytes);
            nextCreated = true;
            fault?.Invoke(StagePoint.BeforeCommit);
            // The pointer and high-water mark are one protected file, replaced atomically.
            // No fallback to a non-atomic write is permitted.
            File.Replace(next, StatePath, null);
            committed = true;
            return new(verified.Version, target);
        }
        finally
        {
            if (nextCreated && !committed)
            {
                try { SafePaths.NoReparse(next); File.Delete(next); } catch (IOException) { }
            }
            if (moved && !committed) SafePaths.Cleanup(root, target);
            if (workCreated) SafePaths.Cleanup(root, work);
        }
    }

    private FileStream Acquire()
    {
        SafePaths.NoReparse(root);
        SafePaths.NoReparse(LockPath);
        SafePaths.NoReparse(StatePath);
        SafePaths.NoReparse(Versions);
        if (!Directory.Exists(Versions)) throw new InvalidDataException("Installation is not initialized.");
        return new FileStream(LockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private InstallState ReadState()
    {
        if (!File.Exists(StatePath)) throw new InvalidDataException("Protected state is missing.");
        var length = new FileInfo(StatePath).Length;
        if (length is < 1 or > 8192) throw new InvalidDataException("Invalid protected state.");
        var clear = ProtectedState.Open(File.ReadAllBytes(StatePath));
        try
        {
            var state = JsonSerializer.Deserialize<InstallState>(clear) ?? throw new InvalidDataException("Invalid state.");
            ReleaseVersion.Parse(state.HighWater);
            if (state.ActiveId is not null && (!Guid.TryParseExact(state.ActiveId, "N", out var id)
                || id == Guid.Empty || state.ActiveId != id.ToString("N")))
                throw new InvalidDataException("Invalid active pointer.");
            _ = ActivePath(state);
            return state;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid state.", ex); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private string? ActivePath(InstallState state)
    {
        if (state.ActiveId is null) return null;
        var path = Path.Combine(Versions, state.ActiveId);
        if (!SafePaths.Within(Versions, path) || !Directory.Exists(path)) throw new InvalidDataException("Active version is missing.");
        SafePaths.NoReparse(path);
        return path;
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        SafePaths.NoReparse(path);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(true);
    }
}
