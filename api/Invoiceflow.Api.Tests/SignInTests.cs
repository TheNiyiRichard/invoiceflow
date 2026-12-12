using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Invoiceflow.Api.Tests;

// Sign-in seen the way an attacker would poke at it: the raw cookie, wrong guesses, and a stolen session
[Collection("api")]
public class SignInTests(ApiFactory factory)
{
    const string CookieName = "__Host-invoiceflow";

    // A browser that doesn't keep cookies, so the test can read and replay them by hand
    HttpClient RawBrowser() => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = false,
    });

    static Task<HttpResponseMessage> Login(HttpClient browser, string email, string password) =>
        browser.PostAsJsonAsync("/api/auth/login", new { email, password });

    // The session cookie's full Set-Cookie line (not the -2fa, -device or -browser ones)
    static string SessionCookie(HttpResponseMessage res)
    {
        Assert.True(res.Headers.TryGetValues("Set-Cookie", out var values), "No Set-Cookie header");
        return Assert.Single(values!, v => v.StartsWith(CookieName + "=", StringComparison.Ordinal));
    }

    static async Task<string?> Title(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString();

    [Fact]
    public async Task The_session_cookie_is_locked_down()
    {
        var (_, email) = await factory.NewAccount("sc");
        var res = await Login(RawBrowser(), email, ApiFactory.Password);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);

        var cookie = SessionCookie(res).ToLowerInvariant();
        Assert.Contains("httponly", cookie);         // JavaScript (and so XSS) can't read it
        Assert.Contains("secure", cookie);           // never sent over plain HTTP
        Assert.Contains("samesite=strict", cookie);  // never sent from another site's page (CSRF)
        Assert.Contains("path=/", cookie);           // __Host- rules: whole site, this host only
        Assert.DoesNotContain("domain=", cookie);
        Assert.DoesNotContain("expires=", cookie);   // gone when the browser closes; the 8-hour limit is inside it
    }

    [Fact]
    public async Task A_wrong_password_and_an_unknown_email_look_the_same()
    {
        var (_, email) = await factory.NewAccount("se");
        var wrongPassword = await Login(factory.NewBrowser(), email, "not the right password at all");
        var unknownEmail = await Login(factory.NewBrowser(), $"nobody-{Guid.NewGuid():N}@example.com", ApiFactory.Password);

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(wrongPassword.StatusCode, unknownEmail.StatusCode);
        Assert.Equal(await Title(wrongPassword), await Title(unknownEmail)); // nothing says which accounts exist
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account()
    {
        var (_, email) = await factory.NewAccount("sl");
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(factory.NewBrowser(), email, $"wrong guess number {i}")).StatusCode);

        // The right password doesn't get in now, and the reply looks exactly like a wrong one
        var right = await Login(factory.NewBrowser(), email, ApiFactory.Password);
        Assert.Equal(HttpStatusCode.Unauthorized, right.StatusCode);
        Assert.Equal("Invalid email or password.", await Title(right));
    }

    [Fact]
    public async Task A_stolen_cookie_stops_working_after_sign_out()
    {
        var (_, email) = await factory.NewAccount("ss");
        var raw = RawBrowser();
        var login = await Login(raw, email, ApiFactory.Password);
        var stolen = SessionCookie(login).Split(';')[0]; // what an attacker would copy: "__Host-invoiceflow=…"

        async Task<HttpStatusCode> With(HttpMethod method, string url)
        {
            var request = new HttpRequestMessage(method, url);
            request.Headers.Add("Cookie", stolen);
            return (await raw.SendAsync(request)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await With(HttpMethod.Get, "/api/auth/me"));
        Assert.Equal(HttpStatusCode.NoContent, await With(HttpMethod.Post, "/api/auth/logout"));

        // Signing out ends the session on the server, so a copy of the cookie is worthless
        Assert.Equal(HttpStatusCode.Unauthorized, await With(HttpMethod.Get, "/api/auth/me"));
        Assert.Equal(HttpStatusCode.Unauthorized, await With(HttpMethod.Get, "/api/clients"));
    }
}