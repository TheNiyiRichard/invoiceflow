using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Dtos;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Invoiceflow.Api.Tests;

// Owner, Accountant and Viewer: who can do what, enforced on the server
[Collection("api")]
public class TeamTests(ApiFactory factory)
{
    record Team(HttpClient Owner, HttpClient Member, string MemberEmail, Guid MemberId);

    // Anyone signed in may use these, whatever their role
    static readonly HashSet<string> AnyoneMayUse = ["POST /api/team/join", "POST /api/team/leave"];

    // A viewer only reads
    static readonly HashSet<string> ViewerMayUse =
    [
        "GET /api/clients", "GET /api/clients/{id:guid}", "GET /api/invoices", "GET /api/invoices/{id:guid}",
        "POST /api/team/join", "POST /api/team/leave",
    ];

    static async Task<MeDto> Me(HttpClient browser) => (await browser.GetFromJsonAsync<MeDto>("/api/auth/me"))!;

    static Task<HttpResponseMessage> Join(HttpClient browser, string token) =>
        browser.PostAsJsonAsync("/api/team/join", new { token });

    // The owner invites someone, and the test reads the link from the email, the way they would
    async Task<(Guid Id, string Token)> Invite(HttpClient owner, string email, string role)
    {
        var res = await owner.PostAsJsonAsync("/api/team/invites", new { email, role });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var member = (await res.Content.ReadFromJsonAsync<TeamMemberDto>())!;
        var mail = factory.Mailbox.To(email).Last(m => m.Subject.Contains("invited you"));
        var link = Regex.Match(mail.Text, @"/join\?invite=([A-Za-z0-9_-]{43})");
        Assert.True(link.Success, "No invite link in the email");
        return (member.Id, link.Groups[1].Value);
    }

    async Task<Team> TeamWith(string tag, string role)
    {
        var (owner, _) = await factory.NewAccount($"{tag}-owner");
        var (member, email) = await factory.NewAccount($"{tag}-member");
        var (id, token) = await Invite(owner, email, role);
        Assert.Equal(HttpStatusCode.NoContent, (await Join(member, token)).StatusCode);
        return new Team(owner, member, email, id);
    }

    async Task<HttpClient> SignIn(string email)
    {
        var browser = factory.NewBrowser();
        var res = await browser.PostAsJsonAsync("/api/auth/login", new { email, password = ApiFactory.Password });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        return browser;
    }

    async Task ExpireInvite(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.TeamMembers.Where(m => m.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.InviteExpiresAt, DateTime.UtcNow.AddMinutes(-1)));
    }

    static async Task AssertFieldError(HttpResponseMessage res, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var errors = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.Contains(errors.EnumerateObject(), e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase));
    }

    // Calls every route under these prefixes, except the allowed ones, and lists any that didn't answer 403.
    // A new route that forgets its policy fails this the day it's written.
    async Task<List<string>> NotRefused(HttpClient browser, HashSet<string> allowed, params string[] prefixes)
    {
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? new[] { "GET" })
                .Select(method => (method, path: "/" + e.RoutePattern.RawText!.TrimStart('/'))))
            .Where(r => prefixes.Any(p => r.path == p || r.path.StartsWith(p + "/")))
            .Distinct()
            .ToList();
        Assert.Contains(routes, r => r.path == "/api/team/invites"); // guard: discovery didn't silently find nothing

        var failures = new List<string>();
        foreach (var (method, path) in routes)
        {
            if (allowed.Contains($"{method} {path}")) continue;
            var url = Regex.Replace(path, @"\{[^}]+\}", Guid.NewGuid().ToString());
            var request = new HttpRequestMessage(new HttpMethod(method), url);
            if (method is "POST" or "PUT" or "PATCH") request.Content = JsonContent.Create(new { });
            var res = await browser.SendAsync(request);
            if (res.StatusCode != HttpStatusCode.Forbidden) failures.Add($"{method} {path} answered {(int)res.StatusCode}");
        }
        return failures;
    }

    [Fact]
    public async Task A_member_works_in_the_owners_account()
    {
        var t = await TeamWith("tw", "Accountant");

        var me = await Me(t.Member);
        Assert.Equal("Accountant", me.Role);
        Assert.Equal("Tester tw-owner", me.AccountName);
        Assert.Equal("Owner", (await Me(t.Owner)).Role);

        // What the accountant adds belongs to the owner's account
        var client = await t.Member.AddClient("Shared client");
        var invoice = await t.Member.AddInvoice(client.Id);
        Assert.Contains((await t.Owner.GetFromJsonAsync<List<ClientDto>>("/api/clients"))!, c => c.Id == client.Id);
        Assert.Equal(HttpStatusCode.OK, (await t.Member.GetAsync($"/api/invoices/{invoice.Id}/pdf")).StatusCode);

        // The owner's log says a team member did it, and the chain still checks out
        var log = (await t.Owner.GetFromJsonAsync<PagedResult<AuditEntryDto>>("/api/audit?pageSize=50"))!.Items;
        Assert.Contains(log, e => e.Action == "team.joined" && e.Actor == "member");
        Assert.Contains(log, e => e.Action == "client.created" && e.TargetId == client.Id && e.Actor == "member");
        Assert.True((await t.Owner.GetFromJsonAsync<AuditVerifyDto>("/api/audit/verify"))!.Intact);
    }

    [Fact]
    public async Task Viewers_can_read_but_every_change_is_refused()
    {
        var t = await TeamWith("tv", "Viewer");
        var client = await t.Owner.AddClient("Owner's client");

        Assert.Contains((await t.Member.GetFromJsonAsync<List<ClientDto>>("/api/clients"))!, c => c.Id == client.Id);
        Assert.Equal(HttpStatusCode.OK, (await t.Member.GetAsync("/api/invoices")).StatusCode);
        Assert.Empty(await NotRefused(t.Member, ViewerMayUse, "/api/clients", "/api/invoices", "/api/team", "/api/audit"));
    }

    [Fact]
    public async Task Accountants_cant_manage_the_team_or_read_the_audit_log()
    {
        var t = await TeamWith("ta", "Accountant");
        Assert.Empty(await NotRefused(t.Member, AnyoneMayUse, "/api/team", "/api/audit"));
    }

    [Fact]
    public async Task Invites_cant_hand_out_ownership_or_invite_yourself()
    {
        var (owner, email) = await factory.NewAccount("tx");
        await AssertFieldError(await owner.PostAsJsonAsync("/api/team/invites", new { email = $"x-{Guid.NewGuid():N}@example.com", role = "Owner" }), "role");
        await AssertFieldError(await owner.PostAsJsonAsync("/api/team/invites", new { email = email.ToUpperInvariant(), role = "Viewer" }), "email");
        Assert.Empty((await owner.GetFromJsonAsync<List<TeamMemberDto>>("/api/team"))!);
    }

    [Theory]
    [InlineData("someone-else", 403)]
    [InlineData("unverified", 403)]
    [InlineData("used-after-leaving", 400)]
    [InlineData("expired", 400)]
    [InlineData("not-a-link", 400)]
    public async Task Invite_links_only_work_once_for_the_invited_verified_address(string attempt, int expected)
    {
        var (owner, _) = await factory.NewAccount("ti-owner");
        var (invitee, email) = await factory.NewAccount("ti-member", verified: attempt != "unverified");
        var (id, token) = await Invite(owner, email, "Accountant");
        var tried = invitee;

        switch (attempt)
        {
            case "someone-else":
                (tried, _) = await factory.NewAccount("ti-other"); // a forwarded link
                break;
            case "used-after-leaving":
                Assert.Equal(HttpStatusCode.NoContent, (await Join(invitee, token)).StatusCode);
                Assert.Equal(HttpStatusCode.NoContent, (await invitee.PostAsync("/api/team/leave", null)).StatusCode);
                break;
            case "expired":
                await ExpireInvite(id);
                break;
            case "not-a-link":
                token = "not-a-real-invite";
                break;
        }

        Assert.Equal(expected, (int)(await Join(tried, token)).StatusCode);
        var me = await Me(tried);
        Assert.Equal("Owner", me.Role); // still in their own account
        Assert.Null(me.AccountName);
    }

    [Fact]
    public async Task Removing_someone_signs_them_out_at_once()
    {
        var t = await TeamWith("tr", "Accountant");
        Assert.Equal(HttpStatusCode.NoContent, (await t.Owner.DeleteAsync($"/api/team/{t.MemberId}")).StatusCode);

        // Not in a minute: on their very next request
        Assert.Equal(HttpStatusCode.Unauthorized, (await t.Member.GetAsync("/api/clients")).StatusCode);

        // Signing in again puts them back in their own account
        var me = await Me(await SignIn(t.MemberEmail));
        Assert.Equal("Owner", me.Role);
        Assert.Null(me.AccountName);
        Assert.Empty((await t.Owner.GetFromJsonAsync<List<TeamMemberDto>>("/api/team"))!);
    }

    [Fact]
    public async Task A_new_role_applies_from_the_next_request()
    {
        var t = await TeamWith("tc", "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await t.Member.PostAsJsonAsync("/api/clients", new { name = "Viewer's try", email = "v@example.com" })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await t.Owner.PutAsJsonAsync($"/api/team/{t.MemberId}", new { role = "Accountant" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await t.Member.GetAsync("/api/clients")).StatusCode); // the old role went with the old session

        var again = await SignIn(t.MemberEmail);
        Assert.Equal("Accountant", (await Me(again)).Role);
        await again.AddClient("Accountant's client");
    }
}