namespace Invoiceflow.Api.Models;

// One thing that happened to an account. Only ever added, never changed or deleted.
public class AuditEntry
{
    public const string AppendOnlyTrigger = "TR_AuditEntries_AppendOnly";

    public long Id { get; set; }                // in the order things happened
    public string OwnerId { get; set; } = "";   // whose account log this is
    public string? ActorId { get; set; }        // the signed-in user who did it; null for a client or Stripe
    public string Actor { get; set; } = "";     // "user", "client" or "stripe"
    public string Action { get; set; } = "";    // a fixed code like "invoice.sent"; the browser turns it into words
    public string? Target { get; set; }         // "INV-0004", a client's name or "Edge on Windows"
    public Guid? TargetId { get; set; }
    public string? IpAddress { get; set; }
    public DateTime At { get; set; }
    public string PreviousHash { get; set; } = ""; // the seal of this account's entry before it (64 zeros for the first)
    public string Hash { get; set; } = "";         // this entry's seal: HMAC-SHA256 over every field above
}