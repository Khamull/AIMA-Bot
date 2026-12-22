using System.Security.Cryptography;
using System.Text.Json;

public static class ConfigVault
{
    private static readonly byte[] Magic = "AIM1"u8.ToArray();
    private const int SaltLength = 16;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int Iterations = 600_000;

    public static byte[] Encrypt(AppConfig config, string passphrase)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(config);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagLength];
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, Iterations, HashAlgorithmName.SHA256, 32);
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, Magic);
            return [.. Magic, .. salt, .. nonce, .. tag, .. ciphertext];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static AppConfig Decrypt(byte[] vault, string passphrase)
    {
        var headerLength = Magic.Length + SaltLength + NonceLength + TagLength;
        if (vault.Length < headerLength || !vault.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new CryptographicException("Configuration vault has an invalid format.");

        var offset = Magic.Length;
        var salt = vault.AsSpan(offset, SaltLength);
        offset += SaltLength;
        var nonce = vault.AsSpan(offset, NonceLength);
        offset += NonceLength;
        var tag = vault.AsSpan(offset, TagLength);
        offset += TagLength;
        var ciphertext = vault.AsSpan(offset);
        var plaintext = new byte[ciphertext.Length];
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, Iterations, HashAlgorithmName.SHA256, 32);
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, Magic);
            return JsonSerializer.Deserialize<AppConfig>(plaintext) ?? throw new CryptographicException("Configuration vault is empty.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }
}
