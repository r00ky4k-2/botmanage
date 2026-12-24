using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CrystalLab.SteamManager.Security;

/// <summary>Local per-user DPAPI secret storage. Never send stored values to the Worker.</summary>
public sealed class WindowsSecretStore
{
    private readonly string _root;
    public WindowsSecretStore()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _root = Path.Combine(local, "CrystalLab", "SteamManager", "secrets");
        Directory.CreateDirectory(_root);
    }
    public void Save(string accountKey, string secret)
    {
        ValidateKey(accountKey);
        ArgumentNullException.ThrowIfNull(secret);
        var clear = Encoding.UTF8.GetBytes(secret);
        try
        {
            var encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            var path = GetPath(accountKey);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, path, true);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    public string? Read(string accountKey)
    {
        ValidateKey(accountKey);
        var path = GetPath(accountKey);
        if (!File.Exists(path)) return null;
        var encrypted = File.ReadAllBytes(path);
        var clear = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    public void Delete(string accountKey)
    {
        ValidateKey(accountKey);
        var path = GetPath(accountKey);
        if (File.Exists(path)) File.Delete(path);
    }
    private string GetPath(string key) => Path.Combine(_root, key + ".bin");
    private static void ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 80 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            throw new ArgumentException("Unsupported account key.", nameof(key));
    }
}
