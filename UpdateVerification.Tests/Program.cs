using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BotManage.UpdateVerification;
using BotManage.PublisherTools;

using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var verifier = new ManifestVerifier(signer.ExportSubjectPublicKeyInfo());
using var fixture = typeof(Program).Assembly.GetManifestResourceStream("SyntheticChannel.Package")
    ?? throw new InvalidOperationException("Synthetic fixture missing.");
using var fixtureBuffer = new MemoryStream();
fixture.CopyTo(fixtureBuffer);
byte[] package = fixtureBuffer.ToArray();
string digest = Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant();
int passed = 0;

byte[] Manifest(string version = "1.2.0", string target = "win-x64", string? hash = null, long? size = null) =>
    JsonSerializer.SerializeToUtf8Bytes(new { version, target, size = size ?? package.Length, sha256 = hash ?? digest });
byte[] Sign(byte[] data) => signer.SignData(data, HashAlgorithmName.SHA256,
    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
void Check(string name, Action test)
{
    test();
    passed++;
    Console.WriteLine("PASS " + name);
}
void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception("Expected rejection.");
}
void Verify(byte[] data, byte[]? sig = null, byte[]? bytes = null, string installed = "1.0.0", string floor = "1.0.0")
{
    using var stream = new MemoryStream(bytes ?? package);
    verifier.Verify(data, sig ?? Sign(data), stream, installed, floor);
}

Check("approved signature and digest", () => Verify(Manifest()));
Check("no publisher key", () => Reject<InvalidOperationException>(() =>
    new ManifestVerifier(null).Verify(Manifest(), Sign(Manifest()), new MemoryStream(package), "1.0.0", "1.0.0")));
Check("default publisher trust", () => {
    using var payload = new MemoryStream(package);
    if (PublisherTrust.SubjectPublicKeyInfoBase64 is null)
        Reject<InvalidOperationException>(() => new ManifestVerifier().Verify(Manifest(), Sign(Manifest()), payload, "1.0.0", "1.0.0"));
    else
        Reject<CryptographicException>(() => new ManifestVerifier().Verify(Manifest(), Sign(Manifest()), payload, "1.0.0", "1.0.0"));
});
Check("wrong key", () => {
    var m = Manifest();
    Reject<CryptographicException>(() => Verify(m, other.SignData(m, HashAlgorithmName.SHA256,
        DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
});
Check("modified manifest", () => {
    var m = Manifest(); var sig = Sign(m); m[5] ^= 1;
    Reject<CryptographicException>(() => Verify(m, sig));
});
Check("bad signature length", () => Reject<InvalidDataException>(() => Verify(Manifest(), new byte[63])));
Check("rollback", () => Reject<InvalidDataException>(() => Verify(Manifest("0.9.9"))));
Check("equal version", () => Reject<InvalidDataException>(() => Verify(Manifest("1.0.0"))));
Check("high-water rollback", () => Reject<InvalidDataException>(() => Verify(Manifest(), floor: "1.3.0")));
Check("invalid version", () => Reject<InvalidDataException>(() => Verify(Manifest("01.2.0"))));
Check("invalid trusted version", () => Reject<InvalidDataException>(() => Verify(Manifest(), floor: "1.0")));
Check("wrong target", () => Reject<InvalidDataException>(() => Verify(Manifest(target: "other"))));
Check("wrong digest", () => Reject<InvalidDataException>(() => Verify(Manifest(hash: new string('0', 64)))));
Check("short package", () => Reject<InvalidDataException>(() => Verify(Manifest(), bytes: package[..^1])));
Check("long package", () => Reject<InvalidDataException>(() => Verify(Manifest(size: 1))));
Check("duplicate field", () => {
    var m = Encoding.UTF8.GetBytes("{\"version\":\"1.2.0\",\"version\":\"1.2.0\",\"target\":\"win-x64\",\"size\":1,\"sha256\":\"" + digest + "\"}");
    Reject<InvalidDataException>(() => Verify(m));
});
Check("unknown field", () => {
    var m = Encoding.UTF8.GetBytes("{\"version\":\"1.2.0\",\"target\":\"win-x64\",\"size\":1,\"sha256\":\"" + digest + "\",\"extra\":1}");
    Reject<InvalidDataException>(() => Verify(m));
});
Check("oversized manifest", () => Reject<InvalidDataException>(() => Verify(new byte[4097])));
Check("synthetic signed publisher chain", () => {
    using var publisher = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var pin = publisher.ExportSubjectPublicKeyInfo();
    using var input = new MemoryStream(package);
    var signed = PublisherOperations.Sign(publisher, pin, "1.2.0", "1.0.0", input, digest);
    using var payload = new MemoryStream(package);
    var verified = new ManifestVerifier(pin).Verify(signed.Manifest, signed.Signature, payload, "1.0.0", "1.1.0");
    if (verified.Version != "1.2.0" || verified.Sha256 != digest) throw new Exception("Chain mismatch.");
    using var rollback = new MemoryStream(package);
    Reject<InvalidDataException>(() => new ManifestVerifier(pin).Verify(
        signed.Manifest, signed.Signature, rollback, "1.0.0", "1.2.0"));
});
Check("signer rejects mismatched publisher", () => {
    using var input = new MemoryStream(package);
    Reject<CryptographicException>(() => PublisherOperations.Sign(signer, other.ExportSubjectPublicKeyInfo(),
        "1.2.0", "1.0.0", input, digest));
});
Check("signer rejects wrong approved digest", () => {
    using var input = new MemoryStream(package);
    Reject<InvalidDataException>(() => PublisherOperations.Sign(signer, signer.ExportSubjectPublicKeyInfo(),
        "1.2.0", "1.0.0", input, new string('0', 64)));
});
Check("signer rejects rollback", () => {
    using var input = new MemoryStream(package);
    Reject<InvalidDataException>(() => PublisherOperations.Sign(signer, signer.ExportSubjectPublicKeyInfo(),
        "1.2.0", "1.2.0", input, digest));
});
Check("encrypted key round trip outside Git", () => {
    var root = Path.Combine(Path.GetTempPath(), "botmanage-key-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    var privateFile = Path.Combine(root, "test-encrypted.p8");
    var publicFile = Path.Combine(root, "test-public.spki");
    var packageFile = Path.Combine(root, "synthetic-package.txt");
    var manifestFile = Path.Combine(root, "manifest.json");
    var signatureFile = Path.Combine(root, "manifest.sig");
    var password = Enumerable.Range(0, 32).Select(_ => "abcdefghijklmnopqrstuvwxyz0123456789"[RandomNumberGenerator.GetInt32(36)]).ToArray();
    try
    {
        KeyFiles.Generate(privateFile, publicFile, password);
        using var key = KeyFiles.OpenPrivate(privateFile, password);
        var pin = KeyFiles.ReadPublic(publicFile);
        using var input = new MemoryStream(package);
        var signed = PublisherOperations.Sign(key, pin, "1.2.0", "1.0.0", input, digest);
        // A local, file-based test channel. Nothing is executed or published.
        KeyFiles.WriteNew(packageFile, package);
        KeyFiles.WriteNew(manifestFile, signed.Manifest);
        KeyFiles.WriteNew(signatureFile, signed.Signature);
        using (var payload = File.OpenRead(packageFile))
            new ManifestVerifier(pin).Verify(File.ReadAllBytes(manifestFile), File.ReadAllBytes(signatureFile),
                payload, "1.0.0", "1.0.0");
        var changed = (byte[])package.Clone(); changed[0] ^= 1;
        using (var tampered = new MemoryStream(changed))
            Reject<InvalidDataException>(() => new ManifestVerifier(pin).Verify(
                File.ReadAllBytes(manifestFile), File.ReadAllBytes(signatureFile), tampered, "1.0.0", "1.0.0"));
        var wrong = (char[])password.Clone(); wrong[0] = wrong[0] == 'a' ? 'b' : 'a';
        try { Reject<CryptographicException>(() => KeyFiles.OpenPrivate(privateFile, wrong).Dispose()); }
        finally { Array.Clear(wrong); }
        var worktree = Path.Combine(root, "worktree");
        Directory.CreateDirectory(worktree);
        File.WriteAllText(Path.Combine(worktree, ".git"), "synthetic");
        try { Reject<InvalidDataException>(() => KeyFiles.OutsideGit(Path.Combine(worktree, "key.p8"))); }
        finally { File.Delete(Path.Combine(worktree, ".git")); Directory.Delete(worktree); }
    }
    finally
    {
        Array.Clear(password);
        if (File.Exists(privateFile)) File.Delete(privateFile);
        if (File.Exists(publicFile)) File.Delete(publicFile);
        foreach (var file in new[] { packageFile, manifestFile, signatureFile })
            if (File.Exists(file)) File.Delete(file);
        Directory.Delete(root);
    }
});
Console.WriteLine($"{passed} tests passed.");
