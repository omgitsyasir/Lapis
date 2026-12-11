using Lapis.Launcher.Core.Extensions;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Lapis.Launcher.Drivers.Extensions;

/// <summary>Ed25519 (RFC 8032) publisher signatures, with keys and signatures as base64.</summary>
public sealed class Ed25519SignatureVerifier : ISignatureVerifier
{
    public bool Verify(string publicKey, string signature, ReadOnlySpan<byte> message)
    {
        byte[] key, sig;

        try
        {
            key = Convert.FromBase64String(publicKey);
            sig = Convert.FromBase64String(signature);
        }
        catch (FormatException)
        {
            return false;
        }

        if (key.Length != Ed25519PublicKeyParameters.KeySize || sig.Length != Ed25519PrivateKeyParameters.SignatureSize)
            return false;

        try
        {
            var verifier = new Ed25519Signer();
            verifier.Init(false, new Ed25519PublicKeyParameters(key, 0));
            var bytes = message.ToArray();
            verifier.BlockUpdate(bytes, 0, bytes.Length);
            return verifier.VerifySignature(sig);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}

/// <summary>A publisher's signing key (the publisher tooling and tests; the launcher itself only verifies).</summary>
public sealed class Ed25519Publisher
{
    private readonly Ed25519PrivateKeyParameters _private;

    private Ed25519Publisher(Ed25519PrivateKeyParameters key) => _private = key;

    /// <summary>Base64 public key to put in a manifest's <see cref="ExtensionManifest.PublisherKey"/>.</summary>
    public string PublicKey => Convert.ToBase64String(_private.GeneratePublicKey().GetEncoded());

    public static Ed25519Publisher FromSeed(byte[] seed32) => new(new Ed25519PrivateKeyParameters(seed32, 0));

    public static Ed25519Publisher Generate()
    {
        var seed = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(seed);
        return FromSeed(seed);
    }

    /// <summary>Signs the manifest's canonical form (with its <see cref="ExtensionManifest.PublisherKey"/> set to this key).</summary>
    public ExtensionManifest Sign(ExtensionManifest manifest)
    {
        var unsigned = manifest with { PublisherKey = PublicKey, Signature = null };
        var signer = new Ed25519Signer();
        signer.Init(true, _private);
        var bytes = ExtensionManifestCanonical.Bytes(unsigned);
        signer.BlockUpdate(bytes, 0, bytes.Length);
        return unsigned with { Signature = Convert.ToBase64String(signer.GenerateSignature()) };
    }
}
