namespace Invoiceflow.Api.Tests;

[Collection("api")]
public class SecurityHeadersTests(ApiFactory factory)
{
    [Theory]
    [InlineData("/api/health")]       // public
    [InlineData("/api/clients")]      // signed out: 401
    [InlineData("/api/no-such-thing")] // nothing there
    public async Task Every_response_carries_the_security_headers(string url)
    {
        var res = await factory.NewBrowser().GetAsync(url);

        Assert.Equal("default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'", Header(res, "Content-Security-Policy"));
        Assert.Equal("nosniff", Header(res, "X-Content-Type-Options"));
        Assert.Equal("DENY", Header(res, "X-Frame-Options"));
        Assert.Equal("no-referrer", Header(res, "Referrer-Policy"));
    }

    static string Header(HttpResponseMessage res, string name) =>
        res.Headers.TryGetValues(name, out var v) || res.Content.Headers.TryGetValues(name, out v) ? string.Join(",", v) : "";
}