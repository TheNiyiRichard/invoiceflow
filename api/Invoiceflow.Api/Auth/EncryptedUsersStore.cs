using Invoiceflow.Api.Data;
using Invoiceflow.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;

namespace Invoiceflow.Api.Auth;

// Identity's own store, except the authenticator-app secret is encrypted before it's saved.
// By default Identity keeps it as plain text, so a copy of the database could generate anyone's 2FA codes.
public class EncryptedUserStore(AppDbContext context, FieldCipher cipher, IdentityErrorDescriber? describer = null)
    : UserOnlyStore<ApplicationUser, AppDbContext, string>(context, describer)
{
    public override Task SetAuthenticatorKeyAsync(ApplicationUser user, string key, CancellationToken cancellationToken) =>
        base.SetAuthenticatorKeyAsync(user, cipher.Encrypt(key, FieldEncryption.AuthenticatorKey), cancellationToken);

    public override async Task<string?> GetAuthenticatorKeyAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        await base.GetAuthenticatorKeyAsync(user, cancellationToken) is { } stored
            ? cipher.Decrypt(stored, FieldEncryption.AuthenticatorKey)
            : null;
}