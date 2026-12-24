using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using BotManage.UpdateVerification;

namespace BotManage.PublisherTools;

public sealed record SignedManifest(byte[] Manifest, byte[] Signature);

public static class PublisherOperations
{
    public static SignedManifest Sign(ECDsa signer, byte[] approvedPublicKey, string version,
        string trustedFloor, Stream package, string approvedSha256)
    {
        if (ReleaseVersion.Parse(version) <= ReleaseVersion.Parse(trustedFloor))
            throw new InvalidDataException("Version must exceed the trusted floor.");
        if (!Regex.IsMatch(approvedSha256, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking))
            throw new InvalidDataException("Invalid approved digest.");
        using var pin = ECDsa.Create();
        pin.ImportSubjectPublicKeyInfo(approvedPublicKey, out var consumed);
        if (consumed != approvedPublicKey.Length || pin.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7"
            || signer.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7"
            || !CryptographicOperations.FixedTimeEquals(pin.ExportSubjectPublicKeyInfo(), signer.ExportSubjectPublicKeyInfo()))
            throw new CryptographicException("Signing key does not match the approved publisher.");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long size = 0;
        int read;
        while ((read = package.Read(buffer, 0, buffer.Length)) != 0)
        {
            size += read;
            if (size > ManifestVerifier.MaxPackageBytes) throw new InvalidDataException("Package is too large.");
            hash.AppendData(buffer, 0, read);
        }
        var digest = hash.GetHashAndReset();
        if (size == 0 || !CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(approvedSha256)))
            throw new InvalidDataException("Package does not match the approved digest.");
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new { version, target = "win-x64", size, sha256 = approvedSha256 });
        var signature = signer.SignData(manifest, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new SignedManifest(manifest, signature);
    }

    public static string Fingerprint(byte[] publicKey) => Convert.ToHexString(SHA256.HashData(publicKey)).ToLowerInvariant();
}
