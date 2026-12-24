using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

[assembly: InternalsVisibleTo("UpdateVerification.Tests")]

namespace BotManage.UpdateVerification;

public sealed record VerifiedManifest(string Version, string Target, long Size, string Sha256);

/// <summary>Verifies bytes only. Does not download, extract, install or execute packages.</summary>
public sealed class ManifestVerifier
{
    public const int MaxManifestBytes = 4096;
    public const long MaxPackageBytes = 512L * 1024 * 1024;
    private static readonly Regex VersionPattern = new(
        @"\A(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex HashPattern = new(@"\A[0-9a-f]{64}\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private readonly byte[]? publicKey;

    public ManifestVerifier()
    {
        if (PublisherTrust.SubjectPublicKeyInfoBase64 is { } encoded)
            publicKey = Convert.FromBase64String(encoded);
    }

    // Only the synthetic test assembly can supply a temporary test key.
    internal ManifestVerifier(byte[] testPublicKey) => publicKey = testPublicKey.ToArray();

    /// <param name="installedVersion">Version of the trusted installed application.</param>
    /// <param name="highestAcceptedVersion">Trusted persisted high-water mark, or installed version on first install.</param>
    public VerifiedManifest Verify(byte[] manifest, byte[] signature, Stream package,
        string installedVersion, string highestAcceptedVersion)
    {
        if (publicKey is null) throw new InvalidOperationException("Publisher key is not configured.");
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(package);
        if (manifest.Length is < 2 or > MaxManifestBytes || signature.Length != 64 || !package.CanRead)
            throw new InvalidDataException("Invalid update input.");

        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(publicKey, out var consumed);
        if (consumed != publicKey.Length || key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
            throw new CryptographicException("Invalid publisher key.");
        if (!key.VerifyData(manifest, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new CryptographicException("Manifest signature is invalid.");

        var parsed = Parse(manifest);
        var candidate = ParseVersion(parsed.Version);
        if (candidate <= ParseVersion(installedVersion) || candidate <= ParseVersion(highestAcceptedVersion))
            throw new InvalidDataException("Update is not newer than the trusted version floor.");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = package.Read(buffer, 0, buffer.Length)) != 0)
        {
            total += read;
            if (total > parsed.Size) throw new InvalidDataException("Package size mismatch.");
            hash.AppendData(buffer, 0, read);
        }
        if (total != parsed.Size || !CryptographicOperations.FixedTimeEquals(
                hash.GetHashAndReset(), Convert.FromHexString(parsed.Sha256)))
            throw new InvalidDataException("Package digest or size mismatch.");
        return parsed;
    }

    private static Version ParseVersion(string? text)
    {
        if (text is null || !VersionPattern.IsMatch(text)) throw new InvalidDataException("Invalid version.");
        var parts = text.Split('.').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        return new Version(parts[0], parts[1], parts[2]);
    }

    private static VerifiedManifest Parse(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 3 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid manifest.");
            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var item in doc.RootElement.EnumerateObject())
                if (item.Name is not ("version" or "target" or "size" or "sha256") || !fields.TryAdd(item.Name, item.Value))
                    throw new InvalidDataException("Unknown or duplicate manifest field.");
            if (fields.Count != 4) throw new InvalidDataException("Missing manifest field.");
            var version = fields["version"].GetString();
            var target = fields["target"].GetString();
            var digest = fields["sha256"].GetString();
            var size = fields["size"].GetInt64();
            ParseVersion(version);
            if (target != "win-x64" || digest is null || !HashPattern.IsMatch(digest) || size is < 1 or > MaxPackageBytes)
                throw new InvalidDataException("Invalid manifest values.");
            return new VerifiedManifest(version!, target, size, digest);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException("Invalid manifest.", ex);
        }
    }
}
