using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Invoiceflow.Api.Audit;
using Invoiceflow.Api.Auth;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Dtos;
using Invoiceflow.Api.Mail;
using Invoiceflow.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Invoiceflow.Api.Controllers;

// Inviting people into your account, and joining someone else's. Sign-in is required by default (Day 15).
// Managing the team is for the owner only. Joining and leaving are for anyone signed in.
[ApiController]
[Route("api/team")]
public class TeamController(AppDbContext db, CurrentUser currentUser, UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn, Sessions sessions, IMailer mailer, IConfiguration config,
    AuditLog audit, TimeProvider clock, ILogger<TeamController> logger) : ControllerBase
{
    const int MaxTeamSize = 10; // invites included
    const string BadInvite = "This invite is invalid, has expired or has already been used. Ask for a new one.";
    const string AlreadyOnATeam = "You're already on a team. Leave it first, then accept this invite.";

    string AccountId => currentUser.AccountId!;
    DateTime Now => clock.GetUtcNow().UtcDateTime;

    // No query filter on this table, so every query names its account
    IQueryable<TeamMember> MyTeam => db.TeamMembers.Where(m => m.AccountId == AccountId);

    // GET /api/team: everyone invited to your account, and who has joined
    [HttpGet]
    [Authorize(Policy = TeamPolicies.Owner)]
    public async Task<List<TeamMemberDto>> GetAll()
    {
        var now = Now;
        var rows = await MyTeam.AsNoTracking()
            .OrderBy(m => m.InvitedAt)
            .Select(m => new
            {
                m.Id, m.Email, m.Role, m.InvitedAt, m.InviteExpiresAt, m.JoinedAt,
                Name = db.Users.Where(u => u.Id == m.UserId).Select(u => u.FullName).FirstOrDefault(),
            })
            .ToListAsync();

        Response.Headers.CacheControl = "no-store";
        return rows.Select(r => new TeamMemberDto(r.Id, r.Email, r.Name, r.Role,
            r.JoinedAt is not null ? "active" : r.InviteExpiresAt > now ? "invited" : "expired",
            Utc(r.InvitedAt), r.JoinedAt is { } joined ? Utc(joined) : null)).ToList();
    }

    // POST /api/team/invites: emails a link that works once, for 7 days, and only for that address.
    // Same rules as emailing a client: a verified sender and the per-user send limit.
    [HttpPost("invites")]
    [Authorize(Policy = TeamPolicies.Owner)]
    [Authorize(Policy = VerifiedEmailRequirement.Policy)]
    [EnableRateLimiting("send")]
    public async Task<ActionResult<TeamMemberDto>> Invite(TeamInviteInput input)
    {
        var email = input.Email.Trim().ToLowerInvariant();
        var role = TeamRoles.Invitable(input.Role);
        var owner = (await users.GetUserAsync(User))!; // the Owner policy: whoever is signed in owns this account

        if (role is null) ModelState.AddModelError(nameof(input.Role), "Choose Accountant or Viewer.");
        if (string.Equals(email, owner.Email, StringComparison.OrdinalIgnoreCase))
            ModelState.AddModelError(nameof(input.Email), "That's you: you already own this account.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var member = await MyTeam.FirstOrDefaultAsync(m => m.Email == email);
        if (member?.JoinedAt is not null) return Refuse(StatusCodes.Status409Conflict, "They're already on your team.");
        if (member is null)
        {
            if (await MyTeam.CountAsync() >= MaxTeamSize)
                return Refuse(StatusCodes.Status409Conflict, $"A team can have up to {MaxTeamSize} people, invites included.");
            member = new TeamMember { Id = Guid.NewGuid(), AccountId = AccountId, Email = email };
            db.TeamMembers.Add(member);
        }

        // Inviting the same person again sends a fresh link, and the old one stops working
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var now = Now;
        member.Role = role!;
        member.InviteHash = Hash(token);
        member.InvitedAt = now;
        member.InviteExpiresAt = now.AddDays(AccountEmail.InviteDays);
        await db.SaveChangesAsync();

        var account = await db.SenderAsync(AccountId); // the business name, as on invoices
        try
        {
            await mailer.SendAsync(AccountEmail.Invite(email, owner.FullName, account.Name, member.Role,
                $"{config["App:WebUrl"]}/join?invite={token}"));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Team invite {MemberId} wasn't sent", member.Id);
            return Refuse(StatusCodes.Status502BadGateway, "Couldn't send the invite email. Try again in a moment.");
        }

        await audit.WriteAsync(AccountId, "team.invited", member.Role, member.Id);
        Response.Headers.CacheControl = "no-store";
        return StatusCode(StatusCodes.Status201Created, new TeamMemberDto(member.Id, member.Email, null, member.Role, "invited", Utc(now), null));
    }

    // PUT /api/team/{id}: a new role. They're signed out everywhere, so it applies from their very next request.
    [HttpPut("{id:guid}")]
    [Authorize(Policy = TeamPolicies.Owner)]
    public async Task<IActionResult> ChangeRole(Guid id, TeamRoleInput input)
    {
        var member = await MyTeam.FirstOrDefaultAsync(m => m.Id == id);
        if (member is null) return NotFound();
        if (TeamRoles.Invitable(input.Role) is not { } role)
        {
            ModelState.AddModelError(nameof(input.Role), "Choose Accountant or Viewer.");
            return ValidationProblem(ModelState);
        }
        if (member.Role == role) return NoContent();

        member.Role = role;
        await db.SaveChangesAsync();
        if (member.UserId is { } userId) await sessions.EndAllAsync(userId);
        await audit.WriteAsync(AccountId, "team.role_changed", $"{await NameOf(member.UserId) ?? "Invite"} → {role}", member.Id);
        return NoContent();
    }

    // DELETE /api/team/{id}: removes someone, or cancels an invite. Out of the account on their very next request.
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = TeamPolicies.Owner)]
    public async Task<IActionResult> Remove(Guid id)
    {
        var member = await MyTeam.FirstOrDefaultAsync(m => m.Id == id);
        if (member is null) return NotFound();
        var name = await NameOf(member.UserId);

        db.TeamMembers.Remove(member);
        await db.SaveChangesAsync();
        if (member.UserId is { } userId) await sessions.EndAllAsync(userId);
        await audit.WriteAsync(AccountId, "team.removed", name ?? $"{member.Role} invite", member.Id);
        return NoContent();
    }

    // POST /api/team/join: the invite page posts here. Anyone signed in (until they join, they own their own account).
    // The link alone isn't enough: it only works for the address it was sent to, once that address is verified.
    [HttpPost("join")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Join(TeamJoinInput input)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();

        var now = Now;
        var hash = Hash(input.Token);
        var invite = await db.TeamMembers.AsNoTracking()
            .FirstOrDefaultAsync(m => m.InviteHash == hash && m.JoinedAt == null && m.InviteExpiresAt > now);
        if (invite is null) return Refuse(StatusCodes.Status400BadRequest, BadInvite);
        if (!string.Equals(invite.Email, user.Email, StringComparison.OrdinalIgnoreCase))
            return Refuse(StatusCodes.Status403Forbidden, "This invite was sent to a different email address. Sign in with that address to accept it.");
        if (!user.EmailConfirmed)
            return Refuse(StatusCodes.Status403Forbidden, "Verify your email first, then open the invite link again.");
        if (await db.TeamMembers.AnyAsync(m => m.UserId == user.Id))
            return Refuse(StatusCodes.Status409Conflict, AlreadyOnATeam);
        if (await db.TeamMembers.AnyAsync(m => m.AccountId == user.Id))
            return Refuse(StatusCodes.Status409Conflict, "Your own account has a team. Remove them first, then accept this invite.");

        // Claimed in one statement: if the link is used twice at once, only one gets through
        try
        {
            var claimed = await db.TeamMembers
                .Where(m => m.Id == invite.Id && m.InviteHash == hash && m.JoinedAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.UserId, user.Id)
                    .SetProperty(m => m.JoinedAt, (DateTime?)now)
                    .SetProperty(m => m.InviteHash, (string?)null));
            if (claimed == 0) return Refuse(StatusCodes.Status400BadRequest, BadInvite);
        }
        catch (Exception ex) when (IsDuplicate(ex))
        {
            return Refuse(StatusCodes.Status409Conflict, AlreadyOnATeam); // two invites accepted at the same moment
        }

        await audit.WriteAsync(invite.AccountId, "team.joined", user.FullName, invite.Id, AuditLog.Member);
        // A new cookie for this browser, now in the team's account. Their other browsers sign in again.
        await signIn.RefreshSignInAsync(user);
        return NoContent();
    }

    // POST /api/team/leave: back to your own account
    [HttpPost("leave")]
    public async Task<IActionResult> Leave()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        var membership = await db.TeamMembers.FirstOrDefaultAsync(m => m.UserId == user.Id);
        if (membership is null) return Refuse(StatusCodes.Status409Conflict, "You're not on anyone else's team.");

        db.TeamMembers.Remove(membership);
        await db.SaveChangesAsync();
        await audit.WriteAsync(membership.AccountId, "team.left", user.FullName, membership.Id, AuditLog.Member);
        await signIn.RefreshSignInAsync(user);
        return NoContent();
    }

    Task<string?> NameOf(string? userId) => userId is null
        ? Task.FromResult<string?>(null)
        : db.Users.Where(u => u.Id == userId).Select(u => (string?)u.FullName).FirstOrDefaultAsync();

    // Only the hash is saved, so a copy of the database can't be turned into working invite links.
    // Plain SHA-256 is enough: the token is 256 random bits, not something a person chose.
    static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    static bool IsDuplicate(Exception ex) => (ex as SqlException ?? ex.InnerException as SqlException) is { Number: 2601 or 2627 };

    static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    ObjectResult Refuse(int status, string title) => Problem(statusCode: status, title: title);
}