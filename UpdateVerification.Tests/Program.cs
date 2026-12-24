using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BotManage.UpdateVerification;

using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var verifier = new ManifestVerifier(signer.ExportSubjectPublicKeyInfo());
byte[] package = Encoding.UTF8.GetBytes("synthetic package, never executed");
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
    new ManifestVerifier().Verify(Manifest(), Sign(Manifest()), new MemoryStream(package), "1.0.0", "1.0.0")));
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
Console.WriteLine($"{passed} tests passed.");
