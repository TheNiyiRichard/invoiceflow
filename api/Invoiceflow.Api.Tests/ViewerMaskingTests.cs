using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Invoiceflow.Api.Auth;
using Invoiceflow.Api.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Invoiceflow.Api.Tests;

// Viewers see that invoices exist, who they're for and where they stand. Never amounts, notes or a client's contact details.
[Collection("api")]
public class ViewerMaskingTests(ApiFactory factory)
{
    const string Address = "42 Hidden Street, Toronto";
    const string Notes = "Pay to account 12345678";
    // 1234.56 + 5% GST: values with a decimal point, so they can't turn up inside an id by chance
    static readonly string[] Amounts = ["1234.56", "61.73", "1296.29"];
    static readonly string[] Prefixes = ["/api/clients", "/api/invoices", "/api/dashboard", "/api/payments"];

    record Team(HttpClient Owner, HttpClient Member, string MemberEmail);
    record Books(Guid ClientId, string ClientMailbox, Guid InvoiceId, string Number);

    async Task<Team> TeamWith(string tag, string role)
    {
        var (owner, _) = await factory.NewAccount($"{tag}-owner");
        var (member, email) = await factory.NewAccount($"{tag}-member");
        var invite = await owner.PostAsJsonAsync("/api/team/invites", new { email, role });
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var mail = factory.Mailbox.To(email).Last(m => m.Subject.Contains("invited you"));
        var token = Regex.Match(mail.Text, @"/join\?invite=([A-Za-z0-9_-]{43})").Groups[1].Value;
        Assert.Equal(HttpStatusCode.NoContent, (await member.PostAsJsonAsync("/api/team/join", new { token })).StatusCode);
        return new Team(owner, member, email);
    }

    // A client with contact details, and an invoice with notes, paid this month, so every screen has something to show
    async Task<Books> Seed(HttpClient owner)
    {
        var mailbox = $"hidden-{Guid.NewGuid():N}";
        var c = await owner.PostAsJsonAsync("/api/clients", new { name = "Lumen Studio", email = $"{mailbox}@example.com", address = Address });
        Assert.Equal(HttpStatusCode.Created, c.StatusCode);
        var client = (await c.Content.ReadFromJsonAsync<ClientDto>())!;

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var i = await owner.PostAsJsonAsync("/api/invoices", new
        {
            clientId = client.Id, issueDate = today, dueDate = today.AddDays(14), notes = Notes,
            lineItems = new[] { new { description = "Brand workshop", quantity = 1, unitPrice = 1234.56m } },
        });
        Assert.Equal(HttpStatusCode.Created, i.StatusCode);
        var invoice = (await i.Content.ReadFromJsonAsync<InvoiceDto>())!;
        Assert.Equal(1296.29m, invoice.Total);
        await factory.MarkPaid(invoice.Id, today, DateTime.UtcNow);
        return new Books(client.Id, mailbox, invoice.Id, invoice.Number);
    }

    // Every GET route under the data prefixes, with real ids filled in. A route added later gets read too.
    async Task<string> ReadEverything(HttpClient browser, Books b)
    {
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("GET") == true)
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => Prefixes.Any(x => p == x || p.StartsWith(x + "/")))
            .Distinct()
            .ToList();
        Assert.Contains("/api/dashboard/cash-flow", routes); // guard: discovery didn't silently find nothing

        var all = new StringBuilder();
        foreach (var path in routes)
        {
            var id = path.StartsWith("/api/clients") ? b.ClientId : b.InvoiceId;
            var res = await browser.GetAsync(Regex.Replace(path, @"\{[^}]+\}", id.ToString()));
            if (res.StatusCode == HttpStatusCode.Forbidden) continue; // refused outright, like the PDF: nothing to leak
            Assert.True(res.IsSuccessStatusCode, $"GET {path} answered {(int)res.StatusCode}");
            all.AppendLine(await res.Content.ReadAsStringAsync());
        }
        return all.ToString();
    }

    [Fact]
    public async Task Viewers_never_receive_amounts_notes_or_contact_details()
    {
        var t = await TeamWith("mv", "Viewer");
        var b = await Seed(t.Owner);

        var owner = await ReadEverything(t.Owner, b);
        var viewer = await ReadEverything(t.Member, b);

        // The owner gets all of it, so the test is looking in the right places
        Assert.All(Amounts, a => Assert.Contains(a, owner));
        Assert.Contains(b.ClientMailbox, owner);
        Assert.Contains(Address, owner);
        Assert.Contains(Notes, owner);

        // The viewer gets none of it: not hidden in the page, never sent
        Assert.All(Amounts, a => Assert.DoesNotContain(a, viewer));
        Assert.DoesNotContain(b.ClientMailbox, viewer);
        Assert.DoesNotContain(Address, viewer);
        Assert.DoesNotContain(Notes, viewer);
        Assert.DoesNotContain("\"stripeReference\"", viewer);

        // But enough to follow the work: which invoices, for whom, and where they stand
        Assert.Contains(b.Number, viewer);
        Assert.Contains("Lumen Studio", viewer);
        Assert.Contains("Brand workshop", viewer);
        Assert.Contains("\"status\":\"Paid\"", viewer);
    }

    [Fact]
    public async Task Accountants_still_see_everything()
    {
        var t = await TeamWith("ma", "Accountant");
        var b = await Seed(t.Owner);

        var accountant = await ReadEverything(t.Member, b);
        Assert.All(Amounts, a => Assert.Contains(a, accountant));
        Assert.Contains(b.ClientMailbox, accountant);
        Assert.Contains(Notes, accountant);
    }

    [Fact]
    public async Task Viewers_still_get_their_own_account_details()
    {
        var t = await TeamWith("mo", "Viewer");

        var me = (await t.Member.GetFromJsonAsync<MeDto>("/api/auth/me"))!;
        Assert.Equal(t.MemberEmail, me.Email);
        Assert.Equal("Viewer", me.Role);
        Assert.NotNull(me.AccountName);

        var sessions = (await t.Member.GetFromJsonAsync<List<SessionDto>>("/api/auth/sessions"))!;
        Assert.Contains(sessions, s => s.Current);
    }

    [Fact]
    public void A_field_nobody_marked_is_hidden_from_viewers()
    {
        // The app's own JSON settings, with a pretend request signed in as each role
        var options = factory.Services.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        var http = factory.Services.GetRequiredService<IHttpContextAccessor>();
        var dto = new FutureDto("Visible", 99.95m);
        try
        {
            http.HttpContext = SignedInAs(TeamRoles.Viewer);
            Assert.Equal("""{"label":"Visible"}""", JsonSerializer.Serialize(dto, options));

            http.HttpContext = SignedInAs(TeamRoles.Owner);
            Assert.Equal("""{"label":"Visible","secret":99.95}""", JsonSerializer.Serialize(dto, options));
        }
        finally
        {
            http.HttpContext = null;
        }
    }

    static DefaultHttpContext SignedInAs(string role) =>
        new() { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "Test")) };
}