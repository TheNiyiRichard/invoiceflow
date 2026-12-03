using System.Security.Claims;
using Invoiceflow.Api.Audit;
using Invoiceflow.Api.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Invoiceflow.Api.Auth;

// Identity's sign-in, plus a session row and an audit entry for every signed-in browser. Password, app code,
// recovery code and trusted device all finish in SignInWithClaimsAsync, so none of them can skip it.
public class AppSignInManager(UserManager<ApplicationUser> users, IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<ApplicationUser> claimsFactory, IOptions<IdentityOptions> options,
    ILogger<SignInManager<ApplicationUser>> logger, IAuthenticationSchemeProvider schemes,
    IUserConfirmation<ApplicationUser> confirmation, Sessions sessions, AuditLog audit)
    : SignInManager<ApplicationUser>(users, contextAccessor, claimsFactory, options, logger, schemes, confirmation)
{
    Guid? keep;      // while refreshing: this browser keeps its session
    Guid? signedIn;  // the session the last sign-in used

    public override async Task SignInWithClaimsAsync(ApplicationUser user, AuthenticationProperties? authenticationProperties, IEnumerable<Claim> additionalClaims)
    {
        var claims = additionalClaims.ToList();
        Guid sid;
        if (keep is { } kept)
        {
            sid = kept; // a refresh, not a new sign-in: nothing to record
        }
        else
        {
            var started = await sessions.StartAsync(Context, user);
            sid = started.Id;
            // "mfa" = a code from the app or a recovery code; "pwd" = the password alone (no 2FA, or a trusted device)
            var withCode = claims.Any(c => c.Type == "amr" && c.Value == "mfa");
            await audit.WriteAsync(user.Id, withCode ? "signin.2fa" : "signin.password", started.Device);
        }
        signedIn = sid;
        await base.SignInWithClaimsAsync(user, authenticationProperties, [.. claims, new Claim(Sessions.ClaimType, sid.ToString())]);
    }

    // Every refresh in this app follows a security-stamp change (2FA on or off, a new 2FA secret,
    // "sign out everywhere else"), which signs every other browser out. Their sessions end now too.
    public override async Task RefreshSignInAsync(ApplicationUser user)
    {
        keep = Context.User.FindFirstValue(ClaimTypes.NameIdentifier) == user.Id ? Sessions.IdOf(Context.User) : null;
        try { await base.RefreshSignInAsync(user); }
        finally { keep = null; }
        await sessions.EndOthersAsync(user.Id, signedIn);
    }

    public override async Task SignOutAsync()
    {
        if (Context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } userId && Sessions.IdOf(Context.User) is { } sid)
        {
            await sessions.EndAsync(userId, sid);
            await audit.WriteAsync(userId, "signout");
        }
        await base.SignOutAsync();
    }
}