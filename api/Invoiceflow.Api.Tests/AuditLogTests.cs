using System.Net;
using System.Net.Http.Json;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Invoiceflow.Api.Tests;

[Collection("api")]
public class AuditLogTests(ApiFactory factory)
{
    static async Task<List<AuditEntryDto>> Activity(HttpClient browser) =>
        (await browser.GetFromJsonAsync<PagedResult<AuditEntryDto>>("/api/audit?pageSize=50"))!.Items;

    [Fact]
    public async Task Sign_ins_changes_and_exports_are_recorded_in_order()
    {
        var (laptop, email) = await factory.NewAccount("al"); // created, verified, signed in
        var phone = factory.NewBrowser();
        Assert.Equal(HttpStatusCode.NoContent,
            (await phone.PostAsJsonAsync("/api/auth/login", new { email, password = ApiFactory.Password })).StatusCode);

        var client = await laptop.AddClient("Audit client");
        var invoice = await laptop.AddInvoice(client.Id);
        // Two autosaves in a row are one "edited" entry
        Assert.Equal(HttpStatusCode.OK, (await laptop.PutAsJsonAsync($"/api/invoices/{invoice.Id}", TestApi.InvoiceBody(client.Id, "First edit"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await laptop.PutAsJsonAsync($"/api/invoices/{invoice.Id}", TestApi.InvoiceBody(client.Id, "Second edit"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await laptop.GetAsync($"/api/invoices/{invoice.Id}/pdf")).StatusCode);

        var log = await Activity(laptop);
        Assert.Equal(new[]
        {
            "invoice.pdf_downloaded", "invoice.updated", "invoice.created", "client.created",
            "signin.password", "alert.new_device", "signin.password", "email.verified", "account.created",
        }, log.Select(e => e.Action));
        Assert.All(log.Take(3), e => Assert.Equal(invoice.Number, e.Target));
        Assert.All(log.Take(3), e => Assert.Equal(invoice.Id, e.TargetId));
        Assert.Equal("Audit client", log[3].Target);
        Assert.All(log, e => Assert.Equal("user", e.Actor));
    }

    [Fact]
    public async Task Nobody_else_sees_your_activity()
    {
        var (owner, _) = await factory.NewAccount("am");
        var client = await owner.AddClient();
        var invoice = await owner.AddInvoice(client.Id);

        var (other, _) = await factory.NewAccount("an");
        var theirs = await Activity(other);

        Assert.Equal(new[] { "signin.password", "email.verified", "account.created" }, theirs.Select(e => e.Action));
        Assert.DoesNotContain(theirs, e => e.TargetId == invoice.Id);
    }

    [Fact]
    public async Task Entries_cannot_be_changed_or_deleted_even_from_outside_the_app()
    {
        await factory.NewAccount("ao"); // so there are entries to try it on
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entries = db.AuditEntries.IgnoreQueryFilters(); // nobody is signed in here
        var before = await entries.CountAsync();

        // The app's lock: EF refuses to save an edit
        var entry = await entries.OrderBy(a => a.Id).FirstAsync();
        entry.Action = "nothing.happened";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        // The database's lock: SQL that goes straight past the app is refused too
        var deleted = await Assert.ThrowsAnyAsync<Exception>(() => entries.ExecuteDeleteAsync());
        Assert.Contains("append-only", deleted.ToString());
        var updated = await Assert.ThrowsAnyAsync<Exception>(() => entries.ExecuteUpdateAsync(s => s.SetProperty(a => a.Action, "nothing.happened")));
        Assert.Contains("append-only", updated.ToString());

        Assert.Equal(before, await entries.CountAsync());
        Assert.False(await entries.AnyAsync(a => a.Action == "nothing.happened"));
    }
}