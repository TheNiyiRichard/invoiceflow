using System.Net;
using System.Net.Http.Json;
using Invoiceflow.Api.Dtos;
using Invoiceflow.Api.Mail;

namespace Invoiceflow.Api.Tests;

// Week 6 in one go, the way a real person meets it. Each step leans on the ones before,
// so a change that breaks how the features fit together fails here even if each feature's own tests pass.
[Collection("api")]
public class SignInJourneyTests(ApiFactory factory)
{
    const string NewPassword = "maple ferry lantern dusk";

    static Task<HttpResponseMessage> Password(HttpClient browser, string email, string password = ApiFactory.Password) =>
        browser.PostAsJsonAsync("/api/auth/login", new { email, password });

    static async Task<bool> CodeAsked(HttpResponseMessage res)
    {
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<LoginStepDto>())!.TwoFactorRequired;
    }

    static async Task<HttpStatusCode> Me(HttpClient browser) => (await browser.GetAsync("/api/auth/me")).StatusCode;

    List<EmailMessage> Alerts(string email) => [.. factory.Mailbox.To(email).Where(m => m.Subject.StartsWith("New sign-in"))];

    [Fact]
    public async Task The_whole_sign_in_story_holds_together()
    {
        // 1. Sign up and verify (NewAccount follows the real link from the email)
        var (laptop, email) = await factory.NewAccount("j");

        // 2. Two-factor on: password, then the app's first code, then ten recovery codes
        var setup = await laptop.PostAsJsonAsync("/api/auth/2fa/setup", new { password = ApiFactory.Password });
        var key = (await setup.Content.ReadFromJsonAsync<TwoFactorSetupDto>())!.SharedKey.Replace(" ", "");
        var enable = await laptop.PostAsJsonAsync("/api/auth/2fa/enable", new { code = Totp.Code(key) });
        var codes = (await enable.Content.ReadFromJsonAsync<RecoveryCodesDto>())!.Codes;
        Assert.Equal(10, codes.Count);

        // 3. A phone: password, then a code, trusted for 30 days. A browser the account hasn't used, so an alert goes out.
        var phone = factory.NewBrowser();
        Assert.True(await CodeAsked(await Password(phone, email)));
        Assert.Equal(HttpStatusCode.NoContent,
            (await phone.PostAsJsonAsync("/api/auth/login/2fa", new { code = Totp.Next(key), trustDevice = true })).StatusCode);
        Assert.Single(Alerts(email));
        Assert.Equal(2, (await laptop.GetFromJsonAsync<List<SessionDto>>("/api/auth/sessions"))!.Count);

        // 4. The phone later: trusted, so the password is enough, and it's recognised (no second alert)
        await phone.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, (await Password(phone, email)).StatusCode);
        Assert.Single(Alerts(email));

        // 5. Phone lost: a borrowed browser gets in with a recovery code instead
        var borrowed = factory.NewBrowser();
        Assert.True(await CodeAsked(await Password(borrowed, email)));
        Assert.Equal(HttpStatusCode.NoContent,
            (await borrowed.PostAsJsonAsync("/api/auth/login/recovery", new { code = codes[0] })).StatusCode);
        Assert.Equal(2, Alerts(email).Count);

        // 6. Worried, they reset the password from a signed-out browser
        Assert.Equal(HttpStatusCode.NoContent,
            (await factory.NewBrowser().PostAsJsonAsync("/api/auth/forgot-password", new { email })).StatusCode);
        var (userId, resetCode) = ApiFactory.ResetLink(Assert.Single(factory.Mailbox.To(email), m => m.Subject.Contains("password")));
        Assert.Equal(HttpStatusCode.NoContent,
            (await factory.NewBrowser().PostAsJsonAsync("/api/auth/reset-password", new { userId, code = resetCode, password = NewPassword })).StatusCode);

        // 7. Every browser is out, the old password is dead, and the trusted phone has to show a code again
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(laptop));
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(phone));
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(borrowed));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Password(factory.NewBrowser(), email)).StatusCode);
        Assert.True(await CodeAsked(await Password(phone, email, NewPassword)));
    }
}