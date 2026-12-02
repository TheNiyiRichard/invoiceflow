using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Invoiceflow.Api.Dtos;
using Invoiceflow.Api.Models;
using Invoiceflow.Api.Payments;
using Microsoft.Extensions.DependencyInjection;

namespace Invoiceflow.Api.Tests;

[Collection("api")]
public class PaymentsTests(ApiFactory factory)
{
    // Paid by card: the client opened the card form, so a Stripe payment is saved on the invoice
    async Task<(Guid Id, string Reference)> CardPaid(HttpClient owner, Guid clientId, DateTime paidAt)
    {
        var invoice = await owner.AddInvoice(clientId);
        await factory.SetStatus(invoice.Id, InvoiceStatus.Sent);
        var token = factory.Services.GetRequiredService<PaymentLinks>().Create(invoice.Id, DateTimeOffset.UtcNow.AddDays(30));
        Assert.Equal(HttpStatusCode.OK, (await factory.NewBrowser().PostAsync($"/api/pay/{token}/intent", null)).StatusCode);
        await factory.MarkPaid(invoice.Id, DateOnly.FromDateTime(paidAt), paidAt);
        return (invoice.Id, factory.Payments.For(invoice.Id).Single().Id);
    }

    [Fact]
    public async Task Lists_paid_invoices_newest_first_with_this_months_total()
    {
        var (owner, _) = await factory.NewAccount("pm"); // a fresh account, so the totals are exact (each invoice is 315.00)
        var client = await owner.AddClient("Paying client");
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        var card = await CardPaid(owner, client.Id, monthStart.AddMinutes(1));
        var byHand = await owner.AddInvoice(client.Id);
        await factory.MarkPaid(byHand.Id, DateOnly.FromDateTime(monthStart), monthStart.AddMinutes(2)); // no card payment
        var earlier = await owner.AddInvoice(client.Id);
        await factory.MarkPaid(earlier.Id, DateOnly.FromDateTime(monthStart.AddMonths(-2)), monthStart.AddMonths(-2).AddDays(3));
        var unpaid = await owner.AddInvoice(client.Id);
        await factory.SetStatus(unpaid.Id, InvoiceStatus.Sent); // sent but unpaid: not a payment
        await owner.AddInvoice(client.Id);                       // a draft: not a payment

        var list = (await owner.GetFromJsonAsync<PaymentsDto>("/api/payments"))!;

        Assert.Equal(3, list.TotalCount);
        Assert.Equal(new[] { byHand.Id, card.Id, earlier.Id }, list.Items.Select(p => p.InvoiceId));
        Assert.Null(list.Items[0].StripeReference);
        Assert.Equal(card.Reference, list.Items[1].StripeReference);
        Assert.Equal("Paying client", list.Items[1].ClientName);
        Assert.Equal(315.00m, list.Items[1].Amount);
        Assert.Equal(630.00m, list.CollectedThisMonth);
        Assert.Equal(2, list.CountThisMonth);
        Assert.Equal(now.ToString("yyyy-MM", CultureInfo.InvariantCulture), list.Month);

        // Paged, and capped at 50 however many are asked for
        var page2 = (await owner.GetFromJsonAsync<PaymentsDto>("/api/payments?page=2&pageSize=2"))!;
        Assert.Equal(earlier.Id, Assert.Single(page2.Items).InvoiceId);
        Assert.Equal(50, (await owner.GetFromJsonAsync<PaymentsDto>("/api/payments?pageSize=100000"))!.PageSize);
    }

    [Fact]
    public async Task Nobody_else_sees_your_payments()
    {
        var (owner, _) = await factory.NewAccount("pn");
        var client = await owner.AddClient();
        var invoice = await owner.AddInvoice(client.Id);
        await factory.MarkPaid(invoice.Id, DateOnly.FromDateTime(DateTime.UtcNow), DateTime.UtcNow);

        var b = await factory.SignedInUser("b");
        var theirs = (await b.GetFromJsonAsync<PaymentsDto>("/api/payments?pageSize=50"))!;
        Assert.DoesNotContain(theirs.Items, p => p.InvoiceId == invoice.Id);
        Assert.Single((await owner.GetFromJsonAsync<PaymentsDto>("/api/payments"))!.Items);
    }

    [Fact]
    public async Task Unknown_time_zone_is_rejected()
    {
        var a = await factory.SignedInUser("a");
        Assert.Equal(HttpStatusCode.BadRequest, (await a.GetAsync("/api/payments?timeZone=Mars/Olympus_Mons")).StatusCode);
    }
}