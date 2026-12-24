using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BotManage.SafeStaging;
using BotManage.UpdateVerification;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Tests require Windows DPAPI.");
using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var wrongSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var pin = signer.ExportSubjectPublicKeyInfo();
var verifier = new ManifestVerifier(pin);
var root = Path.Combine(Path.GetTempPath(), "botmanage-staging-test-" + Guid.NewGuid().ToString("N"));
int count = 0;

void Check(string name, Action action)
{
    action();
    count++;
    Console.WriteLine("PASS " + name);
}
void Reject<T>(Action action) where T : Exception
{
    try { action(); } catch (T) { return; }
    throw new Exception("Expected rejection.");
}
byte[] Zip(params (string Name, string Content, int? Attributes)[] entries)
{
    using var memory = new MemoryStream();
    using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        foreach (var (name, content, attributes) in entries)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.SmallestSize);
            if (attributes.HasValue) entry.ExternalAttributes = attributes.Value;
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    return memory.ToArray();
}
(byte[] Manifest, byte[] Signature) Sign(byte[] archive, string version, ECDsa? key = null)
{
    var manifest = JsonSerializer.SerializeToUtf8Bytes(new {
        version, target = "win-x64", size = archive.Length,
        sha256 = Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant()
    });
    var signature = (key ?? signer).SignData(manifest, HashAlgorithmName.SHA256,
        DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    return (manifest, signature);
}
InstalledStatus Install(StageInstaller installer, byte[] archive, string version, ECDsa? key = null)
{
    var signed = Sign(archive, version, key);
    using var stream = new MemoryStream(archive);
    return installer.Install(signed.Manifest, signed.Signature, stream);
}
var good = Zip(("notes/readme.txt", "Synthetic inert payload.", null));
try
{
    StageInstaller.Initialize(root, "1.0.0");
    var installer = new StageInstaller(root, verifier);
    Check("initial protected state", () => {
        var state = installer.Status();
        if (state.HighWater != "1.0.0" || state.ActiveDirectory is not null) throw new Exception();
    });
    Check("signed synthetic install", () => {
        var state = Install(installer, good, "1.1.0");
        if (state.HighWater != "1.1.0" || state.ActiveDirectory is null
            || File.ReadAllText(Path.Combine(state.ActiveDirectory, "notes", "readme.txt")) != "Synthetic inert payload.")
            throw new Exception();
    });
    var original = installer.Status();
    void Unchanged()
    {
        if (installer.Status() != original) throw new Exception("Active state changed.");
        if (Directory.GetDirectories(Path.Combine(root, "versions")).Length != 1)
            throw new Exception("Unexpected version directory.");
    }
    Check("production pin rejects temporary signer", () => {
        var signed = Sign(good, "1.2.0");
        using var stream = new MemoryStream(good);
        Reject<CryptographicException>(() => new StageInstaller(root).Install(signed.Manifest, signed.Signature, stream));
        Unchanged();
    });
    Check("wrong signing key", () => { Reject<CryptographicException>(() => Install(installer, good, "1.2.0", wrongSigner)); Unchanged(); });
    Check("rollback and equal version", () => {
        Reject<InvalidDataException>(() => Install(installer, good, "1.0.9"));
        Reject<InvalidDataException>(() => Install(installer, good, "1.1.0"));
        Unchanged();
    });
    Check("modified archive", () => {
        var signed = Sign(good, "1.2.0");
        var bad = (byte[])good.Clone(); bad[0] ^= 1;
        using var stream = new MemoryStream(bad);
        Reject<InvalidDataException>(() => installer.Install(signed.Manifest, signed.Signature, stream));
        Unchanged();
    });
    foreach (var name in new[] { "../escape.txt", "/absolute.txt", "a\\\\b.txt", "C:stream", "CON.txt", "x./file.txt" })
        Check("unsafe path rejected", () => {
            var archive = Zip((name, "inert", null));
            Reject<InvalidDataException>(() => Install(installer, archive, "1.2.0")); Unchanged();
        });
    Check("case collision", () => {
        var archive = Zip(("A.txt", "a", null), ("a.txt", "b", null));
        Reject<InvalidDataException>(() => Install(installer, archive, "1.2.0")); Unchanged();
    });
    Check("symbolic link entry", () => {
        var archive = Zip(("link.txt", "target", unchecked((int)0xA0000000)));
        Reject<InvalidDataException>(() => Install(installer, archive, "1.2.0")); Unchanged();
    });
    Check("expansion ratio", () => {
        var archive = Zip(("large.txt", new string('A', 1_000_000), null));
        Reject<InvalidDataException>(() => Install(installer, archive, "1.2.0")); Unchanged();
    });
    Check("archive size limit", () => {
        var signed = Sign(good, "1.2.0");
        using var stream = new MemoryStream(new byte[16 * 1024 * 1024 + 1]);
        Reject<InvalidDataException>(() => installer.Install(signed.Manifest, signed.Signature, stream)); Unchanged();
    });
    foreach (var point in new[] { StagePoint.AfterExtract, StagePoint.AfterMove, StagePoint.BeforeCommit })
        Check("failure leaves previous version active", () => {
            var failing = new StageInstaller(root, verifier, p => { if (p == point) throw new IOException("Synthetic fault."); });
            Reject<IOException>(() => Install(failing, good, "1.2.0")); Unchanged();
        });
    Check("state persists across instances", () => {
        if (new StageInstaller(root, verifier).Status() != original) throw new Exception();
    });
    Check("tampered protected state", () => {
        var statePath = Path.Combine(root, "state.dpapi");
        var saved = File.ReadAllBytes(statePath);
        var bad = (byte[])saved.Clone(); bad[bad.Length / 2] ^= 1;
        try { File.WriteAllBytes(statePath, bad); Reject<CryptographicException>(() => installer.Status()); }
        finally { File.WriteAllBytes(statePath, saved); }
        Unchanged();
    });
    Check("missing state fails closed", () => {
        var statePath = Path.Combine(root, "state.dpapi");
        var backup = Path.Combine(root, "test-state-backup");
        File.Move(statePath, backup);
        try {
            Reject<InvalidDataException>(() => installer.Status());
            Reject<IOException>(() => StageInstaller.Initialize(root, "1.0.0"));
        }
        finally { File.Move(backup, statePath); }
        Unchanged();
    });
    Check("next version and persisted floor", () => {
        var next = Install(installer, good, "1.2.0");
        if (next.HighWater != "1.2.0" || new StageInstaller(root, verifier).Status() != next)
            throw new Exception();
        Reject<InvalidDataException>(() => Install(installer, good, "1.1.5"));
    });
    Console.WriteLine($"{count} tests passed.");
}
finally { SafePaths.Cleanup(Path.GetTempPath(), root); }
