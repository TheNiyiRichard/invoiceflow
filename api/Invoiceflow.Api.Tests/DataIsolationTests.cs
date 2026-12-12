using System.Net.Http.Json;
using Invoiceflow.Api.Dtos;
using Invoiceflow.Api.Models;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Invoiceflow.Api.Tests;

// IdRouteOwnershipTests covers every route with an {id}. This covers the rest: every list and summary.
[Collection("api")]
public class DataIsolationTests(ApiFactory factory)
{
    [Fact]
    public async Task No_list_or_summary_shows_another_accounts_data()
    {
        // A: a client, a sent invoice and a paid one, all easy to spot in any response
        var (a, _) = await factory.NewAccount("ia");
        var marker = $"leak{Guid.NewGuid():N}";
        var client = await a.AddClient(marker, $"{marker}@example.com");
        var sent = await a.AddInvoice(client.Id);
        await factory.SetStatus(sent.Id, InvoiceStatus.Sent);
        var paid = await a.AddInvoice(client.Id);
        await factory.MarkPaid(paid.Id, DateOnly.FromDateTime(DateTime.UtcNow), DateTime.UtcNow);
        string[] markers = [marker, client.Id.ToString(), sent.Id.ToString(), paid.Id.ToString()];

        // Guard: A really can see them, so "B can't" means something
        Assert.Contains(marker, await a.GetStringAsync("/api/clients"));
        Assert.Contains(paid.Id.ToString(), await a.GetStringAsync("/api/payments"));

        // Every GET under /api with no {parameters}, found from the app itself, so new ones are checked too
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("GET") == true)
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => p.StartsWith("/api/") && !p.Contains('{') && !p.StartsWith("/api/health"))
            .Distinct()
            .ToList();
        Assert.Contains("/api/payments", routes); // guard: discovery didn't silently find nothing
        Assert.Contains("/api/dashboard/stats", routes);

        // B: a brand-new account. Whatever each route answers, none of A's data may be in it.
        var (b, _) = await factory.NewAccount("ib");
        var leaks = new List<string>();
        foreach (var route in routes)
        {
            var body = await (await b.GetAsync(route)).Content.ReadAsStringAsync();
            leaks.AddRange(markers.Where(m => body.Contains(m, StringComparison.OrdinalIgnoreCase)).Select(m => $"{route} showed {m}"));
        }
        Assert.Empty(leaks);
    }
}