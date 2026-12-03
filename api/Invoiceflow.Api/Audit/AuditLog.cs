using Invoiceflow.Api.Data;
using Invoiceflow.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Invoiceflow.Api.Audit;

// What happened to each account, who did it, and when. Entries are only ever added:
// the app refuses to change or delete them (AppDbContext), and so does the database (a trigger).
// Only codes, labels and ids go in: never a password, a code, a token, an email address or an amount.
public class AuditLog(AppDbContext db, IHttpContextAccessor http, TimeProvider clock)
{
    public const string User = "user";     // the account holder, signed in (team members join on Day 45)
    public const string Client = "client"; // their client, through a signed payment link
    public const string Stripe = "stripe"; // a verified Stripe webhook

    static readonly TimeSpan MergeEdits = TimeSpan.FromMinutes(10);

    // Saves straight away, so call it after the change it records has been saved
    public async Task WriteAsync(string ownerId, string action, string? target = null, Guid? targetId = null, string actor = User)
    {
        db.AuditEntries.Add(new AuditEntry
        {
            OwnerId = ownerId,
            ActorId = actor == User ? ownerId : null,
            Actor = actor,
            Action = action,
            Target = target is { Length: > 200 } ? target[..200] : target,
            TargetId = targetId,
            IpAddress = actor == Stripe ? null : IpOf(http.HttpContext), // Stripe's servers aren't anyone's location
            At = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync();
    }

    // Autosave saves a draft after every pause in typing. One "edited" entry per 10 minutes of editing is plenty.
    public async Task EditedAsync(string ownerId, string action, string target, Guid targetId)
    {
        var last = await db.AuditEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.OwnerId == ownerId && a.TargetId == targetId)
            .OrderByDescending(a => a.Id)
            .Select(a => new { a.Action, a.At })
            .FirstOrDefaultAsync();
        if (last is not null && last.Action == action && last.At > clock.GetUtcNow().UtcDateTime - MergeEdits) return;
        await WriteAsync(ownerId, action, target, targetId);
    }

    static string? IpOf(HttpContext? context) =>
        context?.Connection.RemoteIpAddress is { } ip ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : null;
}