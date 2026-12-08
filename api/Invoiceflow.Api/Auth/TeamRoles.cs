using System.Security.Claims;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Invoiceflow.Api.Auth;

public static class TeamRoles
{
    public const string Owner = "Owner";           // the account holder: everything, including the team and the audit log
    public const string Accountant = "Accountant"; // the day-to-day work: clients, invoices, sending, PDFs
    public const string Viewer = "Viewer";         // read-only

    // The roles an owner can hand out. Never Owner: an account has exactly one.
    public static string? Invitable(string? role) =>
        new[] { Accountant, Viewer }.FirstOrDefault(r => string.Equals(r, role?.Trim(), StringComparison.OrdinalIgnoreCase));
}

// Reading only needs sign-in (the fallback policy). These two guard everything else.
public static class TeamPolicies
{
    public const string Owner = "TeamOwner"; // the team and the audit log
    public const string CanEdit = "CanEdit"; // creating, changing, sending and exporting
}

public class TeamRoleRequirement(params string[] roles) : IAuthorizationRequirement
{
    public IReadOnlyList<string> Roles { get; } = roles;
}

public class TeamRoleHandler : AuthorizationHandler<TeamRoleRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, TeamRoleRequirement requirement)
    {
        if (requirement.Roles.Contains(CurrentUser.RoleOf(context.User))) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

// Builds the sign-in: Identity's usual claims, plus which account this person works in and their role there.
// It runs at every sign-in and at every security re-check, so the cookie never holds an old answer for long.
public class TeamClaimsFactory(UserManager<ApplicationUser> users, IOptions<IdentityOptions> options, AppDbContext db)
    : UserClaimsPrincipalFactory<ApplicationUser>(users, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        var team = await db.TeamMembers.AsNoTracking()
            .Where(m => m.UserId == user.Id && m.JoinedAt != null)
            .Select(m => new { m.AccountId, m.Role })
            .FirstOrDefaultAsync();
        identity.AddClaim(new Claim(CurrentUser.AccountClaim, team?.AccountId ?? user.Id));
        identity.AddClaim(new Claim(ClaimTypes.Role, team?.Role ?? TeamRoles.Owner));
        return identity;
    }
}