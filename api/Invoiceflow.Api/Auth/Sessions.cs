using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Dtos;
using Invoiceflow.Api.Mail;
using Invoiceflow.Api.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Invoiceflow.Api.Audit;

namespace Invoiceflow.Api.Auth;

// A row per signed-in browser. The sign-in cookie carries its id ("sid"), and every request checks the row
// still exists, so signing a device out from somewhere else takes effect on its very next request.
public class Sessions(AppDbContext db, TimeProvider clock, IMailer mailer, IConfiguration config, AuditLog audit, ILogger<Sessions> logger)
{
    public const string ClaimType = "sid";
    const string BrowserCookie = "__Host-invoiceflow-browser";
    static readonly TimeSpan Lifetime = TimeSpan.FromHours(8); // same as the sign-in cookie
    static readonly TimeSpan SeenEvery = TimeSpan.FromMinutes(5); // "last active" is written at most this often
    const int KeepDays = 180;

    DateTime Now => clock.GetUtcNow().UtcDateTime;

    public static Guid? IdOf(ClaimsPrincipal? user) => Guid.TryParse(user?.FindFirstValue(ClaimType), out var id) ? id : null;

    // Not ended, and younger than the 8-hour cookie
    IQueryable<UserSession> Active(string userId, DateTime now)
    {
        var since = now - Lifetime;
        return db.UserSessions.Where(s => s.UserId == userId && s.EndedAt == null && s.CreatedAt > since);
    }

    // Called for every completed sign-in (see AppSignInManager)
    public async Task<(Guid Id, string Device)> StartAsync(HttpContext http, ApplicationUser user)
    {
        var now = Now;
        var deviceHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(BrowserId(http))));

        // A new account's first sign-in isn't news. After that, every browser we haven't seen is.
        var known = await db.UserSessions.AnyAsync(s => s.UserId == user.Id && s.DeviceHash == deviceHash);
        var signedInBefore = known || await db.UserSessions.AnyAsync(s => s.UserId == user.Id);

        // Tidy up after the check, so a long-unused account still gets its alert
        var cutoff = now.AddDays(-KeepDays);
        await db.UserSessions.Where(s => s.UserId == user.Id && s.LastSeenAt < cutoff).ExecuteDeleteAsync();

        var session = new UserSession
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DeviceHash = deviceHash,
            Device = Describe(http.Request.Headers.UserAgent.ToString()),
            // The address the request came from. Behind a proxy (Week 8) that needs forwarded headers to be right.
            IpAddress = http.Connection.RemoteIpAddress is { } ip ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : null,
            CreatedAt = now,
            LastSeenAt = now,
        };
        db.UserSessions.Add(session);
        await db.SaveChangesAsync();

        if (!known && signedInBefore) await Alert(user, session);
        return (session.Id, session.Device);
    }

    // Runs on every request that carries the sign-in cookie. False = this browser has just been signed out.
    public async Task<bool> ValidateAsync(CookieValidatePrincipalContext ctx)
    {
        var now = Now;
        var userId = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var lastSeen = userId is null || IdOf(ctx.Principal) is not { } id ? null
            : await Active(userId, now).Where(s => s.Id == id).Select(s => (DateTime?)s.LastSeenAt).FirstOrDefaultAsync();

        if (lastSeen is null)
        {
            // Ended, expired, or a cookie from before sessions existed
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            return false;
        }

        if (now - lastSeen.Value > SeenEvery)
        {
            var sid = IdOf(ctx.Principal)!.Value;
            await db.UserSessions.Where(s => s.Id == sid).ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSeenAt, now));
        }
        return true;
    }

    public async Task<List<SessionDto>> ListAsync(ClaimsPrincipal user)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var current = IdOf(user);
        var rows = await Active(userId, Now).AsNoTracking().OrderByDescending(s => s.LastSeenAt).ToListAsync();
        return rows
            .Select(s => new SessionDto(s.Id, s.Device, s.IpAddress, Utc(s.CreatedAt), Utc(s.LastSeenAt), s.Id == current))
            .OrderByDescending(s => s.Current)
            .ToList();
    }

    // False if it isn't this user's, or has already ended
    public async Task<bool> EndAsync(string userId, Guid id)
    {
        var now = Now;
        return await Active(userId, now).Where(s => s.Id == id)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.EndedAt, (DateTime?)now)) == 1;
    }

    public async Task EndOthersAsync(string userId, Guid? keep)
    {
        var now = Now;
        var others = keep is { } k ? Active(userId, now).Where(s => s.Id != k) : Active(userId, now);
        await others.ExecuteUpdateAsync(u => u.SetProperty(s => s.EndedAt, (DateTime?)now));
    }

    public Task EndAllAsync(string userId) => EndOthersAsync(userId, null);

    // A random id in its own long-lived cookie, so the same browser is recognised next time. Only its hash is saved.
    static string BrowserId(HttpContext http)
    {
        var id = http.Request.Cookies[BrowserCookie];
        if (id is { Length: 43 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return id;

        id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        http.Response.Cookies.Append(BrowserCookie, id, new CookieOptions
        {
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromDays(365), IsEssential = true,
        });
        return id;
    }

    // The User-Agent is whatever the browser (or an attacker) sends, so it's only matched against fixed labels.
    // The raw text is never saved or put in an email.
    static string Describe(string ua)
    {
        string? browser = ua.Contains("Edg/") ? "Edge" : ua.Contains("OPR/") ? "Opera" : ua.Contains("Firefox/") ? "Firefox"
            : ua.Contains("Chrome/") ? "Chrome" : ua.Contains("Safari/") ? "Safari" : null;
        string? os = ua.Contains("iPhone") ? "iPhone" : ua.Contains("iPad") ? "iPad" : ua.Contains("Android") ? "Android"
            : ua.Contains("Windows") ? "Windows" : ua.Contains("Mac OS X") ? "Mac" : ua.Contains("Linux") ? "Linux" : null;
        return (browser, os) switch
        {
            (null, null) => "Unknown device",
            (null, _) => os!,
            (_, null) => browser,
            _ => $"{browser} on {os}",
        };
    }

    async Task Alert(ApplicationUser user, UserSession s)
    {
        try
        {
            await mailer.SendAsync(AccountEmail.NewSignIn(user, s.Device, s.IpAddress, s.CreatedAt, $"{config["App:WebUrl"]}/forgot-password"));
            await audit.WriteAsync(user.Id, "alert.new_device", s.Device);
        }
        catch (Exception ex)
        {
            // The sign-in still works. Logged by user id only.
            logger.LogError(ex, "New sign-in alert for user {UserId} wasn't sent", user.Id);
        }
    }

    static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
}