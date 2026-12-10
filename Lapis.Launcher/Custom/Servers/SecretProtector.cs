using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Lapis.SDK;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Servers;

/// <summary>
/// Protects secrets kept in <c>lapis.db</c> (server tokens, secret proxy header values) so the file alone gives
/// nothing away. Windows: DPAPI for the current user (<c>dpapi:v1:</c>). Elsewhere: AES-GCM under a random key in
/// <c>Keys/lapis-secrets.key</c> in the data folder, readable by the user only (<c>aesgcm:v1:</c>). A value that
/// can't be read back (another user, another machine, a lost key) unprotects to null.
/// </summary>
public sealed class SecretProtector
{
    private const string DpapiPrefix = "dpapi:v1:";
    private const string AesPrefix = "aesgcm:v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Lapis.Launcher.ServerSecrets.v1");

    private readonly string _keyPath;
    private readonly bool _useDpapi;
    private readonly ILogger<SecretProtector>? _logger;
    private readonly object _gate = new();
    private byte[]? _key;

    public SecretProtector(ILogger<SecretProtector>? logger = null)
        : this(Path.Combine(AppPaths.GetConfigDirectory(), "Keys", "lapis-secrets.key"), OperatingSystem.IsWindows(), logger)
    {
    }

    /// <param name="useDpapi">False to use the key file on Windows too (tests).</param>
    public SecretProtector(string keyPath, bool useDpapi, ILogger<SecretProtector>? logger = null)
    {
        _keyPath = keyPath;
        _useDpapi = useDpapi && OperatingSystem.IsWindows();
        _logger = logger;
    }

    /// <summary>The protected form of <paramref name="secret"/>; null stays null.</summary>
    public string? Protect(string? secret)
    {
        if (secret == null)
            return null;

        var plain = Encoding.UTF8.GetBytes(secret);

        if (_useDpapi)
            return DpapiPrefix + Convert.ToBase64String(Dpapi.Protect(plain, Entropy));

        var key = Key();
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagSize];

        using (var aes = new AesGcm(key, TagSize))
            aes.Encrypt(nonce, plain, cipher, tag, Entropy);

        var packed = new byte[NonceSize + TagSize + cipher.Length];
        nonce.CopyTo(packed, 0);
        tag.CopyTo(packed, NonceSize);
        cipher.CopyTo(packed, NonceSize + TagSize);

        return AesPrefix + Convert.ToBase64String(packed);
    }

    /// <summary>The secret <paramref name="protectedValue"/> holds, or null when it's null or can't be read.</summary>
    public string? Unprotect(string? protectedValue)
    {
        if (string.IsNullOrEmpty(protectedValue))
            return null;

        try
        {
            if (protectedValue.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                if (!OperatingSystem.IsWindows())
                    return null;

                var data = Convert.FromBase64String(protectedValue[DpapiPrefix.Length..]);

                return Encoding.UTF8.GetString(Dpapi.Unprotect(data, Entropy));
            }

            if (protectedValue.StartsWith(AesPrefix, StringComparison.Ordinal))
            {
                var packed = Convert.FromBase64String(protectedValue[AesPrefix.Length..]);

                if (packed.Length < NonceSize + TagSize || !File.Exists(_keyPath))
                    return null;

                var plain = new byte[packed.Length - NonceSize - TagSize];

                using (var aes = new AesGcm(Key(), TagSize))
                    aes.Decrypt(packed.AsSpan(0, NonceSize), packed.AsSpan(NonceSize + TagSize), packed.AsSpan(NonceSize, TagSize), plain, Entropy);

                return Encoding.UTF8.GetString(plain);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[Servers] A stored secret couldn't be read; it has to be entered again");
        }

        return null;
    }

    private byte[] Key()
    {
        lock (_gate)
        {
            if (_key != null)
                return _key;

            if (File.Exists(_keyPath))
            {
                var existing = File.ReadAllBytes(_keyPath);

                if (existing.Length == 32)
                    return _key = existing;

                _logger?.LogWarning("[Servers] The secrets key at {Path} is damaged; a new one is made, and secrets kept under the old one have to be entered again", _keyPath);
            }

            var key = RandomNumberGenerator.GetBytes(32);

            Directory.CreateDirectory(Path.GetDirectoryName(_keyPath)!);

            // Written readable by the user only before the key goes in
            using (var stream = new FileStream(_keyPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(_keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);

                stream.Write(key);
            }

            return _key = key;
        }
    }

    /// <summary>DPAPI (<c>CryptProtectData</c>) for the current user, without a package for it.</summary>
    private static class Dpapi
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int Size;
            public IntPtr Data;
        }

        private const int UiForbidden = 0x1;

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DataBlob dataIn, string? description, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr handle);

        public static byte[] Protect(byte[] data, byte[] entropy) => Run(data, entropy, protect: true);

        public static byte[] Unprotect(byte[] data, byte[] entropy) => Run(data, entropy, protect: false);

        private static byte[] Run(byte[] data, byte[] entropy, bool protect)
        {
            var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
            var entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);

            try
            {
                var input = new DataBlob { Size = data.Length, Data = dataHandle.AddrOfPinnedObject() };
                var salt = new DataBlob { Size = entropy.Length, Data = entropyHandle.AddrOfPinnedObject() };

                var ok = protect
                    ? CryptProtectData(ref input, null, ref salt, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, ref salt, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);

                if (!ok)
                    throw new CryptographicException(Marshal.GetLastWin32Error());

                try
                {
                    var result = new byte[output.Size];
                    Marshal.Copy(output.Data, result, 0, output.Size);
                    return result;
                }
                finally
                {
                    LocalFree(output.Data);
                }
            }
            finally
            {
                dataHandle.Free();
                entropyHandle.Free();
            }
        }
    }
}
