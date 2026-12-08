using System.ComponentModel.DataAnnotations;

namespace Invoiceflow.Api.Dtos;

public class TeamInviteInput
{
    [Required(ErrorMessage = "Enter their email."), EmailAddress(ErrorMessage = "Enter a valid email address."), StringLength(254)]
    public string Email { get; set; } = "";

    [Required(ErrorMessage = "Choose Accountant or Viewer."), StringLength(20)]
    public string Role { get; set; } = "";
}

public class TeamRoleInput
{
    [Required(ErrorMessage = "Choose Accountant or Viewer."), StringLength(20)]
    public string Role { get; set; } = "";
}

public class TeamJoinInput
{
    [Required, StringLength(100)]
    public string Token { get; set; } = "";
}

// Status: "invited", "expired" or "active". The invite link itself is never returned: it only ever goes in the email.
public record TeamMemberDto(Guid Id, string Email, string? Name, string Role, string Status, DateTime InvitedAt, DateTime? JoinedAt);