using System.Net;
using System.Net.Http.Json;
using Invoiceflow.Api.Dtos;
using Invoiceflow.Api.Mail;

namespace Invoiceflow.Api.Tests;

// Each HttpClient is its own browser, with its own cookies
[Collection("api")]
public class SessionTests(ApiFactory factory)
{
    async Task<HttpClient> SignIn(string email)
    {
        var browser = factory.NewBrowser();
        var res = await browser.PostAsJsonAsync("/api/auth/login", new { email, password = ApiFactory.Password });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        return browser;
    }

    static async Task<List<SessionDto>> List(HttpClient browser) =>
        (await browser.GetFromJsonAsync<List<SessionDto>>("/api/auth/sessions"))!;

    static async Task<HttpStatusCode> Me(HttpClient browser) => (await browser.GetAsync("/api/auth/me")).StatusCode;

    List<EmailMessage> Alerts(string email) => [.. factory.Mailbox.To(email).Where(m => m.Subject.StartsWith("New sign-in"))];

    [Fact]
    public async Task Each_browser_gets_its_own_session_and_signing_out_ends_it()
    {
        var (laptop, email) = await factory.NewAccount("s1");
        var phone = await SignIn(email);

        var fromLaptop = await List(laptop);
        var fromPhone = await List(phone);
        Assert.Equal(2, fromLaptop.Count);
        Assert.NotEqual(fromLaptop.Single(s => s.Current).Id, fromPhone.Single(s => s.Current).Id);

        Assert.Equal(HttpStatusCode.NoContent, (await phone.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.True(Assert.Single(await List(laptop)).Current);
    }

    [Fact]
    public async Task Ending_a_session_signs_that_browser_out_straight_away()
    {
        var (laptop, email) = await factory.NewAccount("s2");
        var stolen = await SignIn(email);
        var other = (await List(laptop)).Single(s => !s.Current);

        Assert.Equal(HttpStatusCode.NoContent, (await laptop.DeleteAsync($"/api/auth/sessions/{other.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await Me(stolen));
        Assert.Equal(HttpStatusCode.OK, await Me(laptop));
        Assert.True(Assert.Single(await List(laptop)).Current);
    }

    [Fact]
    public async Task Signing_out_everywhere_else_keeps_only_this_browser()
    {
        var (laptop, email) = await factory.NewAccount("s3");
        var phone = await SignIn(email);
        var tablet = await SignIn(email);

        Assert.Equal(HttpStatusCode.NoContent, (await laptop.PostAsync("/api/auth/sessions/sign-out-others", null)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, await Me(laptop));
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(phone));
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(tablet));
        Assert.True(Assert.Single(await List(laptop)).Current);
    }

    [Fact]
    public async Task A_new_browser_gets_an_alert_and_a_known_one_does_not()
    {
        var (_, email) = await factory.NewAccount("s4");
        Assert.Empty(Alerts(email)); // a new account's first sign-in isn't news

        var stranger = await SignIn(email);
        var alert = Assert.Single(Alerts(email));
        Assert.Contains("/forgot-password", alert.Text);

        // The same browser coming back is recognised
        await stranger.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent,
            (await stranger.PostAsJsonAsync("/api/auth/login", new { email, password = ApiFactory.Password })).StatusCode);
        Assert.Single(Alerts(email));
    }
}