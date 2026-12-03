using System.Security.Claims;
using Invoiceflow.Api.Auth;
using Invoiceflow.Api.Dtos;
using Invoiceflow.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Invoiceflow.Api.Audit;

namespace Invoiceflow.Api.Controllers;

// Where you're signed in. Sign-in required by default (Day 15), and IdRouteOwnershipTests
// checks another user can't touch these sessions.
[ApiController]
[Route("api/auth/sessions")]
public class SessionsController(Sessions sessions, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, AuditLog audit,
    ILogger<SessionsController> logger) : ControllerBase
{
    string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet]
    public async Task<List<SessionDto>> GetAll()
    {
        Response.Headers.CacheControl = "no-store";
        return await sessions.ListAsync(User);
    }

    // DELETE /api/auth/sessions/{id}: that browser is signed out on its next request.
    // Someone else's session looks exactly like a missing one.
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> End(Guid id)
    {
        if (!await sessions.EndAsync(UserId, id)) return NotFound();
        if (id == Sessions.IdOf(User)) await signIn.SignOutAsync(); // ending this one is just signing out
        logger.LogInformation("User {UserId} ended session {SessionId}", UserId, id);
        await audit.WriteAsync(UserId, "session.ended");
        return NoContent();
    }

    // POST /api/auth/sessions/sign-out-others: every other browser out now, and every trusted device forgotten
    [HttpPost("sign-out-others")]
    public async Task<IActionResult> SignOutOthers()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        await users.UpdateSecurityStampAsync(user); // trusted devices are tied to the old stamp, so they need a code again
        await signIn.RefreshSignInAsync(user);      // this browser stays; AppSignInManager ends the other sessions
        logger.LogInformation("User {UserId} signed out everywhere else", user.Id);
        await audit.WriteAsync(user.Id, "sessions.signed_out_others");
        return NoContent();
    }
}