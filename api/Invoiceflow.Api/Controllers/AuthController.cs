using System.Security.Claims;
using System.Text;
using Invoiceflow.Api.Audit;
using Invoiceflow.Api.Auth;
using Invoiceflow.Api.Dtos;
using Invoiceflow.Api.Mail;
using Invoiceflow.Api.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Invoiceflow.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn,
    IMailer mailer, IConfiguration config, RecoveryCodes recoveryCodes, Sessions sessions, AuditLog audit,
    ILogger<AuthController> logger) : ControllerBase
{
    // One message for every bad link, so nothing can be learned from it
    const string BadLink = "This link is invalid or has expired.";
    const string TimedOut = "Your sign-in timed out. Enter your email and password again.";

    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterInput input)
    {
        var email = input.Email.Trim();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FullName = input.FullName.Trim(),
            BusinessName = string.IsNullOrWhiteSpace(input.BusinessName) ? null : input.BusinessName.Trim(),
        };
        var result = await users.CreateAsync(user, input.Password);
        if (result.Succeeded)
        {
            await audit.WriteAsync(user.Id, "account.created");
            // If the email fails, the account still exists: they can sign in and resend it from the banner
            await SendVerification(user);
            return StatusCode(StatusCodes.Status201Created);
        }

        var emailRejected = false;
        foreach (var e in result.Errors)
        {
            if (e.Code.StartsWith("Password")) ModelState.AddModelError(nameof(input.Password), e.Description);
            else emailRejected = true;
        }
        if (emailRejected) ModelState.AddModelError(nameof(input.Email), "This email can't be used to register.");
        return ValidationProblem(ModelState);
    }

    // POST /api/auth/verify-email: the page the email links to posts here.
    // Never a GET: email scanners open links, and opening a link must not change anything.
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("verify-email")]
    public async Task<IActionResult> VerifyEmail(VerifyEmailInput input)
    {
        var user = await users.FindByIdAsync(input.UserId);
        if (user is null) return InvalidLink();
        if (user.EmailConfirmed) return NoContent(); // an old link clicked again: already done
        if (Decode(input.Code) is not { } token) return InvalidLink();

        var result = await users.ConfirmEmailAsync(user, token);
        if (!result.Succeeded)
        {
            // The same link twice at the same moment (a double click, two tabs, or React running the page twice
            // in development): one request verifies, the other trips Identity's concurrency check. Read the
            // database fresh. If the account is verified now, this click succeeded too.
            var verifiedNow = await users.Users.AsNoTracking().AnyAsync(u => u.Id == user.Id && u.EmailConfirmed);
            return verifiedNow ? NoContent() : InvalidLink();
        }
        await audit.WriteAsync(user.Id, "email.verified");
        return NoContent();
    }

    // POST /api/auth/resend-verification: a fresh link, from the banner. Shares the per-user email limit.
    [Authorize]
    [EnableRateLimiting("send")]
    [HttpPost("resend-verification")]
    public async Task<IActionResult> ResendVerification()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        if (user.EmailConfirmed) return NoContent();
        return await SendVerification(user)
            ? NoContent()
            : Problem(statusCode: StatusCodes.Status502BadGateway, title: "Couldn't send the email. Try again in a moment.");
    }

    // POST /api/auth/forgot-password: always the same empty 204, whether or not the account exists,
    // so this can't be used to find out who has an Invoiceflow account
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordInput input)
    {
        var user = await users.FindByEmailAsync(input.Email.Trim());
        if (user is not null)
        {
            await SendReset(user);
            await audit.WriteAsync(user.Id, "password.reset_requested"); // the owner can see someone asked
        }
        return NoContent();
    }

    // POST /api/auth/reset-password: the page the reset email links to posts here
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword(ResetPasswordInput input)
    {
        var user = await users.FindByIdAsync(input.UserId);
        if (user is null || Decode(input.Code) is not { } token) return InvalidLink();

        // Identity checks the link first (signed, under an hour old, for this account), then the new password's rules.
        // A new password also changes the account's security stamp. That makes this link (and any other
        // outstanding one) stop working, and signs out every browser that was signed in.
        var result = await users.ResetPasswordAsync(user, token, input.Password);
        if (!result.Succeeded)
        {
            var passwordErrors = result.Errors.Where(e => e.Code.StartsWith("Password")).ToList();
            if (passwordErrors.Count == 0) return InvalidLink();
            foreach (var e in passwordErrors) ModelState.AddModelError(nameof(input.Password), e.Description);
            return ValidationProblem(ModelState);
        }

        await sessions.EndAllAsync(user.Id); // off the sessions list too, not just signed out
        await audit.WriteAsync(user.Id, "password.reset");
        await signIn.SignOutAsync(); // this browser too: everyone signs in again with the new password
        logger.LogInformation("Password reset for user {UserId}", user.Id);
        return NoContent();
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginInput input)
    {
        var email = input.Email.Trim();
        var result = await signIn.PasswordSignInAsync(email, input.Password, isPersistent: false, lockoutOnFailure: true);
        if (result.Succeeded) return NoContent(); // includes a trusted device: the password was enough

        // Right password, and 2FA is on: not signed in yet. Only ever said after a correct password.
        if (result.RequiresTwoFactor) return Ok(new LoginStepDto(TwoFactorRequired: true));

        // A wrong password for a real account goes in that account's log. The reply below stays the same.
        if (await users.FindByEmailAsync(email) is { } known)
            await audit.WriteAsync(known.Id, result.IsLockedOut ? "signin.locked" : "signin.failed");

        // Same message for wrong password, unknown email and locked account,
        // so nobody can learn which accounts exist or are locked
        return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid email or password.");
    }

    // POST /api/auth/login/2fa: the code, after the password. Public, because you're not signed in yet:
    // the 5-minute cookie from the password step says who you are. Authenticator codes only.
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("login/2fa")]
    public async Task<IActionResult> LoginTwoFactor(TwoFactorLoginInput input)
    {
        // Who passed the password step on this browser in the last 5 minutes, if anyone
        var pending = await signIn.GetTwoFactorAuthenticationUserAsync();
        if (pending is null) return Problem(statusCode: StatusCodes.Status401Unauthorized, title: TimedOut);

        var code = string.Concat(input.Code.Where(char.IsAsciiDigit));
        // Wrong codes count towards the same 5-strike lockout as wrong passwords
        var result = await signIn.TwoFactorAuthenticatorSignInAsync(code, isPersistent: false, rememberClient: input.TrustDevice);
        if (result.Succeeded) return NoContent();

        await audit.WriteAsync(pending.Id, result.IsLockedOut ? "signin.locked" : "signin.code_failed");
        if (result.IsLockedOut)
        {
            await signIn.SignOutAsync(); // drops the 5-minute cookie too
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Too many wrong codes. Sign-in is locked for 15 minutes.");
        }

        ModelState.AddModelError(nameof(input.Code), "That code didn't work. Use the newest code in your app.");
        return ValidationProblem(ModelState);
    }

    // POST /api/auth/login/recovery: a recovery code instead of the app's code, for a lost phone.
    // Same 5-minute password step and same lockout as the app's code. Each code works once.
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("login/recovery")]
    public async Task<IActionResult> LoginRecovery(RecoveryCodeInput input)
    {
        var user = await signIn.GetTwoFactorAuthenticationUserAsync();
        if (user is null) return Problem(statusCode: StatusCodes.Status401Unauthorized, title: TimedOut);
        if (await users.IsLockedOutAsync(user)) return await LockedOut();

        if (!await recoveryCodes.RedeemAsync(user, input.Code))
        {
            await users.AccessFailedAsync(user); // counts towards the same 5-strike lockout
            var locked = await users.IsLockedOutAsync(user);
            await audit.WriteAsync(user.Id, locked ? "signin.locked" : "signin.recovery_failed");
            if (locked) return await LockedOut();
            ModelState.AddModelError(nameof(input.Code), "That recovery code didn't work. Each one works only once.");
            return ValidationProblem(ModelState);
        }

        await users.ResetAccessFailedCountAsync(user);
        await audit.WriteAsync(user.Id, "recovery_code.used");
        await HttpContext.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme); // the 5-minute cookie is done with
        await signIn.SignInWithClaimsAsync(user, isPersistent: false, [new Claim("amr", "mfa")]);
        logger.LogInformation("User {UserId} signed in with a recovery code", user.Id);
        return NoContent();
    }

    async Task<IActionResult> LockedOut()
    {
        await signIn.SignOutAsync();
        return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Too many wrong codes. Sign-in is locked for 15 minutes.");
    }

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await signIn.SignOutAsync(); // AppSignInManager records it
        return NoContent();
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<MeDto>> Me([FromServices] CurrentUser current)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        var codesLeft = user.TwoFactorEnabled ? await recoveryCodes.RemainingAsync(user.Id) : 0;

        // Working in someone else's account as a team member: whose, so the app can say so
        string? accountName = null;
        if (current.AccountId is { } accountId && accountId != user.Id && await users.FindByIdAsync(accountId) is { } owner)
            accountName = string.IsNullOrWhiteSpace(owner.BusinessName) ? owner.FullName : owner.BusinessName;

        return new MeDto(user.Email!, user.FullName, user.BusinessName, user.EmailConfirmed, user.TwoFactorEnabled, codesLeft,
            current.Role, accountName);
    }

    // Links carry a signed token made for this account. They're never logged.
    async Task<bool> SendVerification(ApplicationUser user)
    {
        try
        {
            var token = await users.GenerateEmailConfirmationTokenAsync(user);
            await mailer.SendAsync(AccountEmail.Verify(user, AccountLink("verify-email", user, token)));
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Verification email for user {UserId} wasn't sent", user.Id);
            return false;
        }
    }

    async Task SendReset(ApplicationUser user)
    {
        try
        {
            var token = await users.GeneratePasswordResetTokenAsync(user);
            await mailer.SendAsync(AccountEmail.Reset(user, AccountLink("reset-password", user, token)));
        }
        catch (Exception ex)
        {
            // Logged, never shown: the reply has to be the same either way
            logger.LogError(ex, "Password reset email for user {UserId} wasn't sent", user.Id);
        }
    }

    string AccountLink(string page, ApplicationUser user, string token) =>
        $"{config["App:WebUrl"]}/{page}?user={Uri.EscapeDataString(user.Id)}&code={WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token))}";

    static string? Decode(string code)
    {
        try { return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code)); }
        catch (FormatException) { return null; }
    }

    IActionResult InvalidLink() => Problem(statusCode: StatusCodes.Status400BadRequest, title: BadLink);
}