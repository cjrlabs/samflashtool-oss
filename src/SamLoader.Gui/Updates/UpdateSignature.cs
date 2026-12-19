using System.Security.Cryptography;

namespace SamLoader.Gui.Updates;

/// <summary>
/// Our own signature over the release feed, because the app has no Authenticode certificate.
/// build/release.ps1 signs <c>releases.{channel}.json</c> with the private key that only lives on the
/// release machine; the app ships the public key (build/update-signing.pub, embedded at build time)
/// and accepts a feed only if the signature matches. ECDSA P-256 / SHA-256, IEEE P1363, base64.
/// </summary>
internal static class UpdateSignature
{
    private const string ResourceName = "SamFlashTool.UpdateSigning.pub";

    private static readonly Lazy<byte[]?> s_publicKey = new(LoadPublicKey);

    /// <summary>False in builds without a key: updates are then switched off.</summary>
    public static bool HasPublicKey => s_publicKey.Value is not null;

    public static bool Verify(ReadOnlySpan<byte> data, string signatureBase64)
        => s_publicKey.Value is { } key && Verify(data, signatureBase64, key);

    /// <param name="data">The exact bytes that were signed.</param>
    /// <param name="signatureBase64">Contents of the .sig file.</param>
    /// <param name="publicKey">SubjectPublicKeyInfo (DER).</param>
    internal static bool Verify(ReadOnlySpan<byte> data, string signatureBase64, byte[] publicKey)
    {
        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signatureBase64.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        using var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportSubjectPublicKeyInfo(publicKey, out _);
        }
        catch (CryptographicException)
        {
            return false;
        }

        return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private static byte[]? LoadPublicKey()
    {
        using var stream = typeof(UpdateSignature).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd().Trim();
        return text.Length == 0 ? null : Convert.FromBase64String(text);
    }
}
