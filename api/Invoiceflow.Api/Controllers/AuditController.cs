using Invoiceflow.Api.Audit;
using Invoiceflow.Api.Auth;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Invoiceflow.Api.Controllers;

// The account's history, newest first. Read-only: there is no route that changes or deletes an entry.
// Owner only: it holds IP addresses and everyone's sign-ins.
[ApiController]
[Route("api/audit")]
[Authorize(Policy = TeamPolicies.Owner)]
public class AuditController(AppDbContext db, CurrentUser currentUser, AuditChain chain) : ControllerBase
{
    const int MaxPageSize = 50;

    string AccountId => currentUser.AccountId!;

    // Scoped twice: this Where, and the query filter in AppDbContext
    IQueryable<Models.AuditEntry> Mine => db.AuditEntries.AsNoTracking().Where(a => a.OwnerId == AccountId);

    [HttpGet]
    public async Task<PagedResult<AuditEntryDto>> GetAll(int page = 1, int pageSize = 20)
    {
        page = Math.Clamp(page, 1, 100_000);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var total = await Mine.CountAsync();
        var rows = await Mine.OrderByDescending(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync();

        Response.Headers.CacheControl = "no-store"; // IP addresses and sign-in history: never cached
        return new PagedResult<AuditEntryDto>(
            rows.Select(a => new AuditEntryDto(a.Id, a.Action, a.Actor, a.Target, a.TargetId, a.IpAddress,
                DateTime.SpecifyKind(a.At, DateTimeKind.Utc))).ToList(),
            page, pageSize, total);
    }

    // GET /api/audit/verify: walks the whole log, oldest first, and checks every link and every seal
    [HttpGet("verify")]
    public async Task<AuditVerifyDto> Verify()
    {
        Response.Headers.CacheControl = "no-store";
        var expected = AuditChain.Genesis;
        var count = 0;

        await foreach (var e in Mine.OrderBy(a => a.Id).AsAsyncEnumerable())
        {
            // Linked to something other than the entry before it: one in between was removed, or this one was slipped in
            if (e.PreviousHash != expected) return new AuditVerifyDto(false, count, e.Id, "link_broken", null);
            // Linked correctly, but its contents no longer match its seal: it was changed
            if (!chain.HasValidSeal(e)) return new AuditVerifyDto(false, count, e.Id, "entry_changed", null);
            expected = e.Hash;
            count++;
        }
        return new AuditVerifyDto(true, count, null, null, count == 0 ? null : expected);
    }
}