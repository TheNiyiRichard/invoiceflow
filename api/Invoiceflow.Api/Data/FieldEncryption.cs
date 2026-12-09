using Microsoft.EntityFrameworkCore;

namespace Invoiceflow.Api.Data;

// Which fields are encrypted at rest, and the one-off job that encrypts values saved before Day 47
public static class FieldEncryption
{
    // Each value is bound to its column, so ciphertext moved into a different column won't decrypt
    public const string ClientEmail = "Clients.Email";
    public const string ClientAddress = "Clients.Address";
    public const string AuthenticatorKey = "AspNetUserTokens.AuthenticatorKey";

    public sealed class LegacyClient
    {
        public Guid Id { get; set; }
        public string Email { get; set; } = "";
        public string? Address { get; set; }
    }

    public sealed class LegacyKey
    {
        public string UserId { get; set; } = "";
        public string Value { get; set; } = "";
    }

    // Plain SQL on purpose: the app only ever reads encrypted values, so these old ones can't go through it.
    // Safe to run on every startup: once everything is encrypted, it finds nothing.
    public static async Task EncryptLegacyRowsAsync(AppDbContext db, FieldCipher cipher, ILogger logger)
    {
        var clients = await db.Database.SqlQuery<LegacyClient>($"""
            SELECT Id, Email, Address FROM Clients
            WHERE Email NOT LIKE 'v1:%' OR (Address IS NOT NULL AND Address NOT LIKE 'v1:%')
            """).ToListAsync();
        foreach (var c in clients)
        {
            if (!FieldCipher.IsEncrypted(c.Email))
                await db.Database.ExecuteSqlAsync($"UPDATE Clients SET Email = {cipher.Encrypt(c.Email, ClientEmail)} WHERE Id = {c.Id}");
            if (c.Address is not null && !FieldCipher.IsEncrypted(c.Address))
                await db.Database.ExecuteSqlAsync($"UPDATE Clients SET Address = {cipher.Encrypt(c.Address, ClientAddress)} WHERE Id = {c.Id}");
        }

        var keys = await db.Database.SqlQuery<LegacyKey>($"""
            SELECT UserId, Value FROM AspNetUserTokens
            WHERE LoginProvider = '[AspNetUserStore]' AND Name = 'AuthenticatorKey' AND Value NOT LIKE 'v1:%'
            """).ToListAsync();
        foreach (var k in keys)
            await db.Database.ExecuteSqlAsync($"""
                UPDATE AspNetUserTokens SET Value = {cipher.Encrypt(k.Value, AuthenticatorKey)}
                WHERE UserId = {k.UserId} AND LoginProvider = '[AspNetUserStore]' AND Name = 'AuthenticatorKey'
                """);

        if (clients.Count + keys.Count > 0)
            logger.LogInformation("Encrypted {Clients} client(s) and {Keys} authenticator key(s) saved before field encryption", clients.Count, keys.Count);
    }
}