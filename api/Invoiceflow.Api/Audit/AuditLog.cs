using Invoiceflow.Api.Auth;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Invoiceflow.Api.Audit;

// What happened to each account, who did it, and when. Entries are only ever added:
// the app refuses to change or delete them (AppDbContext), and so does the database (a trigger).
// Each one is sealed to the one before it (AuditChain), so changes made around both locks still show.
// Only codes, labels and ids go in: never a password, a code, a token, an email address or an amount.
public class AuditLog(AppDbContext db, AuditChain chain, CurrentUser currentUser, IHttpContextAccessor http, TimeProvider clock)
{
    public const string User = "user";     // the account's owner, signed in
    public const string Member = "member"; // someone on the owner's team, signed in (ActorId says who)
    public const string Client = "client"; // their client, through a signed payment link
    public const string Stripe = "stripe"; // a verified Stripe webhook

    static readonly TimeSpan MergeEdits = TimeSpan.FromMinutes(10);
    const int MaxAttempts = 10;

    // Saves straight away, so call it after the change it records has been saved
    public async Task WriteAsync(string ownerId, string action, string? target = null, Guid? targetId = null, string actor = User)
    {
        var at = clock.GetUtcNow().UtcDateTime;
        var ip = actor == Stripe ? null : IpOf(http.HttpContext); // Stripe's servers aren't anyone's location

        // Working in this account as a team member, not as its owner: record the teammate, not the owner
        var signedIn = currentUser.Id;
        if (actor == User && signedIn is not null && signedIn != ownerId && currentUser.AccountId == ownerId) actor = Member;
        var actorId = actor switch { User => ownerId, Member => signedIn, _ => null };

        for (var attempt = 1; ; attempt++)
        {
            // This account's newest entry. Its seal goes into the new one, linking them.
            var previous = await db.AuditEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.OwnerId == ownerId)
                .OrderByDescending(a => a.Id)
                .Select(a => a.Hash)
                .FirstOrDefaultAsync() ?? AuditChain.Genesis;

            var entry = new AuditEntry
            {
                OwnerId = ownerId,
                ActorId = actorId,
                Actor = actor,
                Action = action,
                Target = target is { Length: > 200 } ? target[..200] : target,
                TargetId = targetId,
                IpAddress = ip,
                At = at,
                PreviousHash = previous,
            };
            entry.Hash = chain.Seal(entry);
            db.AuditEntries.Add(entry);

            try
            {
                await db.SaveChangesAsync();
                return;
            }
            catch (DbUpdateException ex) when (attempt < MaxAttempts && ex.InnerException is SqlException { Number: 2601 or 2627 })
            {
                // Another request linked to the same entry a moment earlier, and an entry can only have one
                // next one (a unique index). Link to the new newest entry instead.
                db.Entry(entry).State = EntityState.Detached;
            }
        }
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