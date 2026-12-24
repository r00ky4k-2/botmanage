namespace BotManage.UpdateVerification;

// Owner-approved P-256 publisher SPKI (SHA-256 42ebbfcb907b66cd8919b7e1412d1058d3b15b42d359de7a72a6562e2d0639d1).
// Rotate only through a separately reviewed release of the trusted verifier.
internal static class PublisherTrust
{
    internal static string? SubjectPublicKeyInfoBase64 => "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEne5/Q+mEcKfXC1bc+QubzY3S9KtXk5qQqUaUymSk1zHK2VQRvNtTgyFmkqPxRDNv55WBep4NLwLKaaTlmp+feg==";
}
