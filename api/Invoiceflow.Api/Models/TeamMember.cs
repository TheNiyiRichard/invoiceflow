namespace Invoiceflow.Api.Models;

// Someone invited into an owner's account. Until they accept, UserId is null and only the hash of their link is kept.
public class TeamMember
{
    public Guid Id { get; set; }
    public string AccountId { get; set; } = "";  // the owner's user id: whose clients and invoices
    public string Email { get; set; } = "";      // who was invited (lower case); the link only works for this address
    public string Role { get; set; } = "";       // Accountant or Viewer
    public string? UserId { get; set; }          // who accepted
    public string? InviteHash { get; set; }      // SHA-256 of the link's token; cleared once it's used
    public DateTime InviteExpiresAt { get; set; }
    public DateTime InvitedAt { get; set; }
    public DateTime? JoinedAt { get; set; }
}