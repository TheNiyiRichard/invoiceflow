using System.Globalization;
using Invoiceflow.Api.Auth;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Dtos;
using Invoiceflow.Api.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Invoiceflow.Api.Controllers;

// Money that came in. Sign-in is required by default (Day 15), so EndpointAuthTests already covers this route.
[ApiController]
[Route("api/payments")]
public class PaymentsController(AppDbContext db, CurrentUser currentUser) : ControllerBase
{
    const int MaxPageSize = 50;

    string AccountId => currentUser.AccountId!;

    // Every query starts here: only the signed-in user's paid invoices.
    // The owner check is written out even though the query filter also applies: two locks, not one.
    IQueryable<Invoice> MyPayments => db.Invoices.AsNoTracking()
        .Where(i => i.OwnerId == AccountId && i.Status == InvoiceStatus.Paid && i.PaidAt != null);

    // GET /api/payments?timeZone=America/Toronto&page=1&pageSize=20
    [HttpGet]
    public async Task<ActionResult<PaymentsDto>> GetAll(string? timeZone, int page = 1, int pageSize = 20)
    {
        var zone = UserTime.FindZone(timeZone);
        if (zone is null)
        {
            ModelState.AddModelError("timeZone", "Unknown time zone.");
            return ValidationProblem(ModelState);
        }
        // Capped, so nobody can ask for a million rows in one request
        page = Math.Clamp(page, 1, 100_000);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var total = await MyPayments.CountAsync();
        var rows = await MyPayments
            .OrderByDescending(i => i.PaidAt).ThenByDescending(i => i.Number)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(i => new { i.Id, i.Number, ClientName = i.Client.Name, i.Total, i.PaidAt, i.StripePaymentIntentId })
            .ToListAsync();

        // "This month" is the user's month, not the server's
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);
        var firstOfMonth = new DateTime(local.Year, local.Month, 1);
        var from = UserTime.ToUtc(firstOfMonth, zone);
        var to = UserTime.ToUtc(firstOfMonth.AddMonths(1), zone);
        var thisMonth = MyPayments.Where(i => i.PaidAt >= from && i.PaidAt < to);

        return new PaymentsDto(
            rows.Select(r => new PaymentDto(r.Id, InvoiceMath.FormatNumber(r.Number), r.ClientName, r.Total,
                DateTime.SpecifyKind(r.PaidAt!.Value, DateTimeKind.Utc), r.StripePaymentIntentId)).ToList(),
            page, pageSize, total,
            await thisMonth.SumAsync(i => i.Total), await thisMonth.CountAsync(),
            firstOfMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture));
    }
}