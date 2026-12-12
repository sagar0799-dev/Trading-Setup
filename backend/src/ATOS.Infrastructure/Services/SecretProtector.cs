using System.Security.Cryptography;
using System.Text;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Services;

/// <summary>
/// Encrypts broker and news API credentials at rest using AES-256-GCM (when Security:EncryptionKey is configured)
/// or ASP.NET Core DataProtection (Windows DPAPI + AES-256 locally).
/// </summary>
public sealed class SecretProtector : ISecretProtector
{
    private const string AesPrefix = "ENC:v1:AES:";
    private const string DpPrefix = "ENC:v1:DP:";
    private readonly IDataProtector _dp;
    private readonly byte[]? _aesKey;
    private readonly ILogger<SecretProtector> _logger;

    public SecretProtector(
        IDataProtectionProvider dpProvider,
        IOptions<SecurityOptions> security,
        ILogger<SecretProtector> logger)
    {
        _dp = dpProvider.CreateProtector("ATOS.TradingCredentials.v1");
        _logger = logger;

        var configuredKey = security.Value.EncryptionKey;
        if (string.IsNullOrWhiteSpace(configuredKey))
            configuredKey = Environment.GetEnvironmentVariable("CREDENTIAL_ENCRYPTION_KEY") ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(configuredKey))
        {
            _aesKey = SHA256.HashData(Encoding.UTF8.GetBytes(configuredKey));
        }
    }

    public string Protect(string? plainText)
    {
        if (string.IsNullOrWhiteSpace(plainText)) return string.Empty;
        var trimmed = plainText.Trim();
        if (trimmed.StartsWith("ENC:v1:", StringComparison.Ordinal)) return trimmed;

        if (_aesKey != null)
        {
            var plainBytes = Encoding.UTF8.GetBytes(trimmed);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[plainBytes.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(_aesKey, 16);
            aes.Encrypt(nonce, plainBytes, cipher, tag);

            var combined = new byte[nonce.Length + tag.Length + cipher.Length];
            Buffer.BlockCopy(nonce, 0, combined, 0, nonce.Length);
            Buffer.BlockCopy(tag, 0, combined, nonce.Length, tag.Length);
            Buffer.BlockCopy(cipher, 0, combined, nonce.Length + tag.Length, cipher.Length);
            return $"{AesPrefix}{Convert.ToBase64String(combined)}";
        }

        return $"{DpPrefix}{_dp.Protect(trimmed)}";
    }

    public string Unprotect(string? protectedOrPlain)
    {
        if (string.IsNullOrWhiteSpace(protectedOrPlain)) return string.Empty;

        try
        {
            if (protectedOrPlain.StartsWith(AesPrefix, StringComparison.Ordinal))
            {
                if (_aesKey == null)
                {
                    _logger.LogWarning("AES-protected credential cannot be decrypted because Security:EncryptionKey is missing.");
                    return string.Empty;
                }
                var raw = Convert.FromBase64String(protectedOrPlain[AesPrefix.Length..]);
                if (raw.Length < 28) return string.Empty;
                var nonce = raw.AsSpan(0, 12);
                var tag = raw.AsSpan(12, 16);
                var cipher = raw.AsSpan(28);
                var plain = new byte[cipher.Length];
                using var aes = new AesGcm(_aesKey, 16);
                aes.Decrypt(nonce, cipher, tag, plain);
                return Encoding.UTF8.GetString(plain);
            }

            if (protectedOrPlain.StartsWith(DpPrefix, StringComparison.Ordinal))
            {
                return _dp.Unprotect(protectedOrPlain[DpPrefix.Length..]);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to decrypt stored credential; operator may need to re-enter it.");
            return string.Empty;
        }

        return protectedOrPlain;
    }

    public string Mask(string? protectedOrPlain)
    {
        var raw = Unprotect(protectedOrPlain);
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return raw.Length <= 4 ? "****" : $"****{raw[^4..]}";
    }
}
