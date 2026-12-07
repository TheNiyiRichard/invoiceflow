using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Invoiceflow.Api.Audit;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Dtos;
using Invoiceflow.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Invoiceflow.Api.Tests;

// Changes made around both locks (the app and the trigger), the way a database admin could, must still show
[Collection("api")]
public class AuditChainTests(ApiFactory factory)
{
    static async Task<AuditVerifyDto> Verify(HttpClient browser) =>
        (await browser.GetFromJsonAsync<AuditVerifyDto>("/api/audit/verify"))!;

    static async Task<List<AuditEntryDto>> Activity(HttpClient browser) =>
        (await browser.GetFromJsonAsync<PagedResult<AuditEntryDto>>("/api/audit?pageSize=50"))!.Items;

    // Switches the append-only trigger off, makes a change, and switches it back on
    async Task AsDatabaseAdmin(Func<AppDbContext, Task> change)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlRawAsync("DISABLE TRIGGER [TR_AuditEntries_AppendOnly] ON [AuditEntries];");
        try { await change(db); }
        finally { await db.Database.ExecuteSqlRawAsync("ENABLE TRIGGER [TR_AuditEntries_AppendOnly] ON [AuditEntries];"); }
    }

    [Fact]
    public async Task An_untouched_log_verifies()
    {
        var (browser, _) = await factory.NewAccount("cu");
        var client = await browser.AddClient();
        await browser.AddInvoice(client.Id);
        var total = (await browser.GetFromJsonAsync<PagedResult<AuditEntryDto>>("/api/audit"))!.TotalCount;

        var res = await browser.GetAsync("/api/audit/verify");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(res.Headers.CacheControl?.NoStore);
        var result = (await res.Content.ReadFromJsonAsync<AuditVerifyDto>())!;

        Assert.True(result.Intact);
        Assert.Equal(total, result.Checked);
        Assert.Null(result.BrokenAtId);
        Assert.Matches("^[0-9a-f]{64}$", result.Head);
    }

    [Fact]
    public async Task A_changed_entry_is_caught()
    {
        var (browser, _) = await factory.NewAccount("ce");
        await browser.AddClient("Chain client");
        var changed = (await Activity(browser)).Single(e => e.Action == "client.created");

        await AsDatabaseAdmin(db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.Id == changed.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Target, "Someone else")));

        var result = await Verify(browser);
        Assert.False(result.Intact);
        Assert.Equal(changed.Id, result.BrokenAtId);
        Assert.Equal("entry_changed", result.Problem);
    }

    [Fact]
    public async Task A_removed_entry_is_caught()
    {
        var (browser, _) = await factory.NewAccount("cr");
        await browser.AddClient("First");
        await browser.AddClient("Second");
        var log = await Activity(browser); // newest first: Second, First, then the sign-up entries
        var removed = log[1];
        var next = log[0];

        await AsDatabaseAdmin(db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.Id == removed.Id).ExecuteDeleteAsync());

        var result = await Verify(browser);
        Assert.False(result.Intact);
        Assert.Equal(next.Id, result.BrokenAtId); // the entry after the gap points at one that isn't there
        Assert.Equal("link_broken", result.Problem);
    }

    [Fact]
    public async Task An_entry_forged_without_the_key_is_caught()
    {
        var (browser, email) = await factory.NewAccount("cf");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ownerId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        var head = await db.AuditEntries.IgnoreQueryFilters()
            .Where(a => a.OwnerId == ownerId).OrderByDescending(a => a.Id).Select(a => a.Hash).FirstAsync();

        // Append-only doesn't stop adding. This one links to the real head, with a well-formed seal made with the wrong key.
        var forged = new AuditEntry
        {
            OwnerId = ownerId, ActorId = ownerId, Actor = "user", Action = "2fa.enabled",
            At = DateTime.UtcNow, PreviousHash = head,
        };
        forged.Hash = new AuditChain(RandomNumberGenerator.GetBytes(32)).Seal(forged);
        db.AuditEntries.Add(forged);
        await db.SaveChangesAsync();

        var result = await Verify(browser);
        Assert.False(result.Intact);
        Assert.Equal(forged.Id, result.BrokenAtId);
        Assert.Equal("entry_changed", result.Problem);
    }

    [Fact]
    public async Task Many_writes_at_once_still_make_one_chain()
    {
        var (browser, _) = await factory.NewAccount("cc"); // 3 entries: created, verified, signed in
        await Task.WhenAll(Enumerable.Range(1, 8).Select(i => browser.AddClient($"Client {i}")));

        var result = await Verify(browser);
        Assert.True(result.Intact);
        Assert.Equal(11, result.Checked); // nothing lost, nothing forked
    }
}