using System.Security.Cryptography;
using System.Text;

namespace SamLoader.Core.Fus;

/// <summary>
/// Authentication helpers for the Samsung Firmware Update Server (FUS).
/// </summary>
internal static class FusAuth
{
    // This auth key is provided by @henr1kas and @ducthoe
    private static readonly byte[] AuthAesKey =
    [
        0x42, 0x2e, 0x73, 0x73, 0x36, 0x17, 0xae, 0x2b, 0x19, 0x89, 0x40, 0xfd, 0x4e, 0x32, 0xb0, 0xa5,
    ];

    private const string NonceChars = "abcdefghijklmnopqrstuvwxyz0123456789";

    private static byte[] AuthenticateBlock(byte[] block)
    {
        using var aes = Aes.Create();
        aes.Key = AuthAesKey;
        return aes.EncryptEcb(block, PaddingMode.None);
    }

    /// <summary>
    /// Derives the request signature from the server-provided (encrypted) nonce.
    /// </summary>
    public static string DecryptNonce(string input)
    {
        var block = new byte[16];
        Array.Fill(block, (byte)'0');
        var bytes = Encoding.UTF8.GetBytes(input);
        Array.Copy(bytes, block, Math.Min(bytes.Length, 16));
        return Convert.ToHexStringLower(AuthenticateBlock(block));
    }

    private static string GenerateClientNonce()
    {
        var sb = new StringBuilder(16);
        for (var i = 0; i < 16; i++)
            sb.Append(NonceChars[RandomNumberGenerator.GetInt32(NonceChars.Length)]);
        return sb.ToString();
    }

    private static string Md5Hex(string s) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(s)));

    /// <summary>
    /// Computes the client nonce and signature used by the SmartHistory endpoint.
    /// </summary>
    public static (string ClientNonce, string Signature) ComputeHistoryHeaders(string model)
    {
        var clientNonce = GenerateClientNonce();
        var authHash = Md5Hex($"auth:{clientNonce}:00000001");
        var interfaceHash = Md5Hex($"interface:{model.ToUpperInvariant()}");
        var signature = Md5Hex($"{authHash}:FUS:{interfaceHash}");
        return (clientNonce, signature);
    }
}
