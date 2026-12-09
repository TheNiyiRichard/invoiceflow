using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Invoiceflow.Api.Tests;

// What someone with a copy of the database would see
[Collection("api")]
public class FieldEncryptionTests(ApiFactory factory)
{
    static readonly FieldCipher Cipher = new(RandomNumberGenerator.GetBytes(32));

    async Task<T> InDatabase<T>(Func<AppDbContext, Task<T>> read)
    {
        using var scope = factory.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    Task<string?> StoredEmail(Guid clientId) => InDatabase(db =>
        db.Database.SqlQuery<string?>($"SELECT Email AS Value FROM Clients WHERE Id = {clientId}").SingleAsync());

    Task<string?> StoredAddress(Guid clientId) => InDatabase(db =>
        db.Database.SqlQuery<string?>($"SELECT Address AS Value FROM Clients WHERE Id = {clientId}").SingleAsync());

    Task<string?> StoredKey(string email) => InDatabase(db => db.Database.SqlQuery<string?>($"""
        SELECT t.Value FROM AspNetUserTokens t JOIN AspNetUsers u ON u.Id = t.UserId
        WHERE u.Email = {email} AND t.Name = 'AuthenticatorKey'
        """).SingleAsync());

    Task Sql(FormattableString sql) => InDatabase(db => db.Database.ExecuteSqlAsync(sql));

    static async Task<string> SetUpAuthenticator(HttpClient browser)
    {
        var res = await browser.PostAsJsonAsync("/api/auth/2fa/setup", new { password = ApiFactory.Password });
        return (await res.Content.ReadFromJsonAsync<TwoFactorSetupDto>())!.SharedKey.Replace(" ", "");
    }

    [Fact]
    public void The_same_text_encrypts_differently_every_time()
    {
        var a = Cipher.Encrypt("amara@example.com", FieldEncryption.ClientEmail);
        var b = Cipher.Encrypt("amara@example.com", FieldEncryption.ClientEmail);

        Assert.StartsWith("v1:", a);
        Assert.NotEqual(a, b); // so two clients with the same email can't be spotted in a dump
        Assert.Equal("amara@example.com", Cipher.Decrypt(a, FieldEncryption.ClientEmail));
        Assert.Equal("amara@example.com", Cipher.Decrypt(b, FieldEncryption.ClientEmail));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("other-key")]
    [InlineData("other-column")]
    [InlineData("not-encrypted")]
    public void Anything_but_the_genuine_value_is_refused(string attempt)
    {
        var stored = Cipher.Encrypt("amara@example.com", FieldEncryption.ClientEmail);
        var middle = stored.Length / 2;

        Assert.ThrowsAny<CryptographicException>(() => attempt switch
        {
            "changed" => Cipher.Decrypt(stored[..middle] + (stored[middle] == 'A' ? 'B' : 'A') + stored[(middle + 1)..], FieldEncryption.ClientEmail),
            "other-key" => new FieldCipher(RandomNumberGenerator.GetBytes(32)).Decrypt(stored, FieldEncryption.ClientEmail),
            "other-column" => Cipher.Decrypt(stored, FieldEncryption.ClientAddress),
            _ => Cipher.Decrypt("amara@example.com", FieldEncryption.ClientEmail),
        });
    }

    [Fact]
    public void A_short_key_stops_the_app_starting()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Encryption:Key"] = Convert.ToBase64String(new byte[16]) })
            .Build();
        Assert.Throws<InvalidOperationException>(() => FieldCipher.ReadKey(config));
    }

    [Fact]
    public async Task A_clients_email_and_address_are_ciphertext_in_the_database()
    {
        var a = await factory.SignedInUser("a");
        var email = $"enc-{Guid.NewGuid():N}@example.com";
        var res = await a.PostAsJsonAsync("/api/clients", new { name = "Encrypted client", email, address = "7 Quiet Lane, Halifax" });
        var client = (await res.Content.ReadFromJsonAsync<ClientDto>())!;

        var storedEmail = await StoredEmail(client.Id);
        var storedAddress = await StoredAddress(client.Id);
        Assert.StartsWith("v1:", storedEmail);
        Assert.DoesNotContain("enc-", storedEmail);
        Assert.StartsWith("v1:", storedAddress);
        Assert.DoesNotContain("Quiet Lane", storedAddress);

        // The app reads them back as normal
        var read = (await a.GetFromJsonAsync<ClientDto>($"/api/clients/{client.Id}"))!;
        Assert.Equal(email, read.Email);
        Assert.Equal("7 Quiet Lane, Halifax", read.Address);
    }

    [Fact]
    public async Task The_authenticator_secret_is_ciphertext_in_the_database()
    {
        var (browser, email) = await factory.NewAccount("ek");
        var key = await SetUpAuthenticator(browser);

        var stored = await StoredKey(email);
        Assert.StartsWith("v1:", stored);
        Assert.DoesNotContain(key, stored);

        // And 2FA still works, reading the secret back through the store
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsJsonAsync("/api/auth/2fa/enable", new { code = Totp.Code(key) })).StatusCode);
    }

    [Fact]
    public async Task Values_saved_before_encryption_get_encrypted_once()
    {
        var (browser, email) = await factory.NewAccount("el");
        var client = await browser.AddClient("Old client", "placeholder@example.com");
        var key = await SetUpAuthenticator(browser);

        // As if saved before Day 47: plain text, straight into the database
        await Sql($"UPDATE Clients SET Email = 'old-client@example.com', Address = '1 Old Road' WHERE Id = {client.Id}");
        await Sql($"""
            UPDATE AspNetUserTokens SET Value = {key}
            WHERE Name = 'AuthenticatorKey' AND UserId = (SELECT Id FROM AspNetUsers WHERE Email = {email})
            """);

        var cipher = factory.Services.GetRequiredService<FieldCipher>();
        await InDatabase(async db => { await FieldEncryption.EncryptLegacyRowsAsync(db, cipher, NullLogger.Instance); return 0; });

        var stored = await StoredEmail(client.Id);
        Assert.StartsWith("v1:", stored);
        Assert.StartsWith("v1:", await StoredKey(email));
        var read = (await browser.GetFromJsonAsync<ClientDto>($"/api/clients/{client.Id}"))!;
        Assert.Equal("old-client@example.com", read.Email);
        Assert.Equal("1 Old Road", read.Address);
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsJsonAsync("/api/auth/2fa/enable", new { code = Totp.Code(key) })).StatusCode);

        // A second run finds nothing to do, and never encrypts twice
        await InDatabase(async db => { await FieldEncryption.EncryptLegacyRowsAsync(db, cipher, NullLogger.Instance); return 0; });
        Assert.Equal(stored, await StoredEmail(client.Id));
    }
}