using System.Security.Claims;

namespace Invoiceflow.Api.Auth;

// Who is making this request, and in which account, read from the sign-in cookie
public class CurrentUser(IHttpContextAccessor accessor)
{
    public const string AccountClaim = "acct";

    ClaimsPrincipal? User => accessor.HttpContext?.User;

    // The person signed in
    public string? Id => User?.FindFirstValue(ClaimTypes.NameIdentifier);

    // Whose clients and invoices they're working on: their own, or the account they joined as a team member.
    // A cookie from before teams existed has no claim, and it can only be their own account.
    public string? AccountId => User?.FindFirstValue(AccountClaim) ?? Id;

    public string Role => User is null ? TeamRoles.Owner : RoleOf(User);

    public static string RoleOf(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.Role) ?? TeamRoles.Owner;
}