using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Invoiceflow.Api.Models;

namespace Invoiceflow.Api.Audit;

// Seals each audit entry to the one before it. Change, remove or forge an entry and the chain breaks at that point.
// HMAC, not a plain hash: the key lives outside the database, so someone who can edit the database can't re-seal it.
public class AuditChain(byte[] key)
{
    // What each account's first entry links to
    public static readonly string Genesis = new('0', 64);

    public string Seal(AuditEntry e)
    {
        // Every field, in a fixed order, as a JSON array, so text can't be shifted from one field into the next
        var fields = JsonSerializer.SerializeToUtf8Bytes(new string?[]
        {
            "v1", e.PreviousHash, e.OwnerId, e.ActorId, e.Actor, e.Action, e.Target,
            e.TargetId?.ToString("D"), e.IpAddress, e.At.Ticks.ToString(CultureInfo.InvariantCulture),
        });
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, fields));
    }

    public bool HasValidSeal(AuditEntry e) => string.Equals(Seal(e), e.Hash, StringComparison.Ordinal);

    // Fails at startup rather than writing entries nobody can verify
    public static byte[] ReadKey(IConfiguration config)
    {
        byte[]? key = null;
        try { key = Convert.FromBase64String(config["Audit:Key"] ?? ""); } catch (FormatException) { }
        if (key is not { Length: >= 32 })
            throw new InvalidOperationException("Audit:Key missing or shorter than 32 bytes. Set it with dotnet user-secrets (see README).");
        return key;
    }
}