using System.Security.Cryptography;

namespace ATOS.Infrastructure.Services;

/// <summary>
/// Pure RFC 6238 TOTP generator for Shoonya 2FA (Base32 secret -> 6-digit 30-second HMAC-SHA1 code).
/// </summary>
public static class TotpGenerator
{
    public static string ComputeTotp(string base32Secret, DateTimeOffset? timestamp = null)
    {
        if (string.IsNullOrWhiteSpace(base32Secret))
            return string.Empty;

        var keyBytes = DecodeBase32(base32Secret);
        if (keyBytes.Length == 0)
            return string.Empty;

        var unixSeconds = (timestamp ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var timestep = unixSeconds / 30L;

        Span<byte> counter = stackalloc byte[8];
        for (int i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(timestep & 0xFF);
            timestep >>= 8;
        }

        using var hmac = new HMACSHA1(keyBytes);
        var hash = hmac.ComputeHash(counter.ToArray());
        var offset = hash[^1] & 0x0F;
        var binaryCode =
            ((hash[offset] & 0x7F) << 24) |
            ((hash[offset + 1] & 0xFF) << 16) |
            ((hash[offset + 2] & 0xFF) << 8) |
            (hash[offset + 3] & 0xFF);

        var otp = binaryCode % 1_000_000;
        return otp.ToString("D6");
    }

    private static byte[] DecodeBase32(string input)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var cleaned = input.Trim().Replace(" ", "").Replace("-", "").TrimEnd('=').ToUpperInvariant();
        if (cleaned.Length == 0) return Array.Empty<byte>();

        var output = new List<byte>();
        int buffer = 0, bitsLeft = 0;

        foreach (var c in cleaned)
        {
            var val = alphabet.IndexOf(c);
            if (val < 0) return Array.Empty<byte>();
            buffer = (buffer << 5) | val;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                output.Add((byte)((buffer >> (bitsLeft - 8)) & 0xFF));
                bitsLeft -= 8;
            }
        }
        return output.ToArray();
    }
}
