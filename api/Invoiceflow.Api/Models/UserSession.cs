namespace Invoiceflow.Api.Models;

// One signed-in browser. Kept after it ends, so a browser that comes back is recognised (no new-device email).
public class UserSession
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public string DeviceHash { get; set; } = ""; // SHA-256 of the browser's random id cookie, never the id itself
    public string Device { get; set; } = "";     // "Chrome on Windows": a fixed label, never the raw User-Agent
    public string? IpAddress { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime LastSeenAt { get; set; }
    public DateTime? EndedAt { get; set; }
}