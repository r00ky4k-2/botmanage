using System.Security.Cryptography;
using BotManage.PublisherTools;

return PublisherCli.Run(args);

internal static class PublisherCli
{
    public static int Run(string[] args)
    {
        try
        {
            if (args is ["keygen", var privatePath, var publicPath])
            {
                var password = ReadPassword("New password: ");
                try
                {
                    var confirm = ReadPassword("Confirm password: ");
                    try
                    {
                        if (!password.AsSpan().SequenceEqual(confirm)) throw new InvalidDataException();
                        KeyFiles.Generate(privatePath, publicPath, password);
                    }
                    finally { Array.Clear(confirm); }
                }
                finally { Array.Clear(password); }
                Console.WriteLine("Encrypted private key and public SPKI created.");
                return 0;
            }
            if (args is ["fingerprint", var publicFile])
            {
                Console.WriteLine(PublisherOperations.Fingerprint(KeyFiles.ReadPublic(publicFile)));
                return 0;
            }
            if (args is ["sign", var privateFile, var approvedPublic, var version, var floor,
                var packageFile, var approvedHash, var manifestFile, var signatureFile])
            {
                // All inputs and outputs must be outside a Git worktree. Never overwrite.
                var packagePath = KeyFiles.OutsideGit(packageFile);
                var manifestPath = KeyFiles.OutsideGit(manifestFile);
                var signaturePath = KeyFiles.OutsideGit(signatureFile);
                if (string.Equals(manifestPath, signaturePath, StringComparison.OrdinalIgnoreCase)
                    || File.Exists(manifestPath) || File.Exists(signaturePath)) throw new IOException();
                var pin = KeyFiles.ReadPublic(approvedPublic);
                var password = ReadPassword("Private key password: ");
                try
                {
                    using var key = KeyFiles.OpenPrivate(privateFile, password);
                    using var package = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var signed = PublisherOperations.Sign(key, pin, version, floor, package, approvedHash);
                    KeyFiles.WriteNew(manifestPath, signed.Manifest);
                    KeyFiles.WriteNew(signaturePath, signed.Signature);
                }
                finally { Array.Clear(password); }
                Console.WriteLine("Manifest and detached signature created. Nothing was published.");
                return 0;
            }
            Console.Error.WriteLine("Usage: keygen <private-abs> <public-abs> | fingerprint <public-abs> | sign <private-abs> <approved-public-abs> <version> <trusted-floor> <package-abs> <approved-sha256> <manifest-abs> <signature-abs>");
            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
            or ArgumentException or InvalidOperationException or FormatException)
        {
            // Do not log paths, passwords, key bytes, or exception messages.
            Console.Error.WriteLine("Operation refused or failed. Check paths, key, version and approved digest.");
            return 1;
        }
    }

    private static char[] ReadPassword(string prompt)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected) throw new InvalidOperationException();
        Console.Write(prompt);
        var buffer = new char[1024];
        int length = 0;
        try
        {
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); break; }
                if (key.Key == ConsoleKey.Backspace) { if (length > 0) buffer[--length] = '\0'; continue; }
                if (!char.IsControl(key.KeyChar) && length < buffer.Length) buffer[length++] = key.KeyChar;
            }
            return buffer[..length];
        }
        finally { Array.Clear(buffer); }
    }
}
