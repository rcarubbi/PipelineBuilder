using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace PipelineBuilder.Infrastructure.Persistence;

public sealed class PipelineSecretsOptions
{
    public const string SectionName = "PipelineSecrets";
    public string EncryptionKey { get; set; } = "";
}

public sealed class PipelineSecretProtector
{
    private const byte FormatVersion = 1;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private readonly byte[] _key;

    public PipelineSecretProtector(IOptions<PipelineSecretsOptions> options) =>
        _key = Convert.FromBase64String(options.Value.EncryptionKey);

    public byte[] Protect(Guid pipelineId, string environment, string name, string value)
    {
        var plaintext = Encoding.UTF8.GetBytes(value);
        var payload = new byte[1 + NonceLength + TagLength + plaintext.Length];
        payload[0] = FormatVersion;
        var nonce = payload.AsSpan(1, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        var tag = payload.AsSpan(1 + NonceLength, TagLength);
        var ciphertext = payload.AsSpan(1 + NonceLength + TagLength);
        try
        {
            using var aes = new AesGcm(_key, TagLength);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData(pipelineId, environment, name));
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        return payload;
    }

    public string Unprotect(Guid pipelineId, string environment, string name, byte[] payload)
    {
        if (payload.Length < 1 + NonceLength + TagLength || payload[0] != FormatVersion)
            throw new InvalidOperationException("Stored pipeline secret has an unsupported encryption format.");

        var plaintext = new byte[payload.Length - 1 - NonceLength - TagLength];
        try
        {
            using var aes = new AesGcm(_key, TagLength);
            aes.Decrypt(payload.AsSpan(1, NonceLength), payload.AsSpan(1 + NonceLength + TagLength),
                payload.AsSpan(1 + NonceLength, TagLength), plaintext, AssociatedData(pipelineId, environment, name));
            return Encoding.UTF8.GetString(plaintext);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException("Stored pipeline secret could not be decrypted. Verify the configured encryption key.");
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private static byte[] AssociatedData(Guid pipelineId, string environment, string name) =>
        Encoding.UTF8.GetBytes($"{pipelineId:N}\0{environment}\0{name}");
}
