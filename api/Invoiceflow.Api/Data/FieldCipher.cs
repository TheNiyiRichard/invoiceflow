using System.Security.Cryptography;
using System.Text;

namespace Invoiceflow.Api.Data;

// AES-256-GCM for sensitive fields at rest. A copy of the database (a backup, a leaked dump, read access)
// shows only ciphertext. Each value gets a fresh random nonce, so the same email encrypts differently every time.
// The purpose ("Clients.Email") is bound in, so a value moved into a different column won't decrypt.
public class FieldCipher(byte[] key)
{
    const string Prefix = "v1:"; // the key version: a new key can be added later without losing old values
    const int NonceSize = 12;
    const int TagSize = 16;

    public string Encrypt(string plain, string purpose)
    {
        var data = Encoding.UTF8.GetBytes(plain);
        var output = new byte[NonceSize + data.Length + TagSize];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, data, output.AsSpan(NonceSize, data.Length), output.AsSpan(NonceSize + data.Length), Encoding.UTF8.GetBytes(purpose));
        return Prefix + Convert.ToBase64String(output);
    }

    // Throws if the value isn't encrypted, was changed, was made with another key, or belongs to another column
    public string Decrypt(string stored, string purpose)
    {
        if (!IsEncrypted(stored)) throw new CryptographicException("Not an encrypted value.");
        byte[] input;
        try { input = Convert.FromBase64String(stored[Prefix.Length..]); }
        catch (FormatException) { throw new CryptographicException("Encrypted value is damaged."); }
        if (input.Length < NonceSize + TagSize) throw new CryptographicException("Encrypted value is too short.");

        var plain = new byte[input.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(input.AsSpan(0, NonceSize), input.AsSpan(NonceSize, plain.Length), input.AsSpan(NonceSize + plain.Length), plain, Encoding.UTF8.GetBytes(purpose));
        return Encoding.UTF8.GetString(plain);
    }

    public static bool IsEncrypted(string? value) => value?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    // Fails at startup rather than saving values nobody can read back
    public static byte[] ReadKey(IConfiguration config)
    {
        byte[]? key = null;
        try { key = Convert.FromBase64String(config["Encryption:Key"] ?? ""); } catch (FormatException) { }
        if (key is not { Length: 32 })
            throw new InvalidOperationException("Encryption:Key missing or not 32 bytes. Set it with dotnet user-secrets (see README).");
        return key;
    }
}