using Invoiceflow.Api.Auth;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Dtos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Invoiceflow.Api.Controllers;

// Your own account's history, newest first. Read-only: there is no route that changes or deletes an entry.
// Sign-in is required by default (Day 15), so EndpointAuthTests already covers this route.
[ApiController]
[Route("api/audit")]
public class AuditController(AppDbContext db, CurrentUser currentUser) : ControllerBase
{
    const int MaxPageSize = 50;

    string UserId => currentUser.Id!;

    [HttpGet]
    public async Task<PagedResult<AuditEntryDto>> GetAll(int page = 1, int pageSize = 20)
    {
        page = Math.Clamp(page, 1, 100_000);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        // Scoped twice: this Where, and the query filter in AppDbContext
        var mine = db.AuditEntries.AsNoTracking().Where(a => a.OwnerId == UserId);
        var total = await mine.CountAsync();
        var rows = await mine.OrderByDescending(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync();

        Response.Headers.CacheControl = "no-store"; // IP addresses and sign-in history: never cached
        return new PagedResult<AuditEntryDto>(
            rows.Select(a => new AuditEntryDto(a.Id, a.Action, a.Actor, a.Target, a.TargetId, a.IpAddress,
                DateTime.SpecifyKind(a.At, DateTimeKind.Utc))).ToList(),
            page, pageSize, total);
    }
}