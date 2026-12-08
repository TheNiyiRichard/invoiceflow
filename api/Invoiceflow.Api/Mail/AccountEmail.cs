using Invoiceflow.Api.Models;
using System.Globalization;
using Invoiceflow.Api.Auth;

namespace Invoiceflow.Api.Mail;

// Emails about your own account, from Invoiceflow itself
public static class AccountEmail
{
    public const int LinkHours = 24;
    public const int InviteDays = 7;

    public static EmailMessage Verify(ApplicationUser user, string link)
    {
        var first = FirstName(user);

        var html = InvoiceEmail.Page("Invoiceflow", "Verify your email",
            InvoiceEmail.P($"Hi {InvoiceEmail.H(first)},") +
            InvoiceEmail.P("Confirm this is your email address, and you can start sending invoices."),
            link, "Verify email",
            $"This link works for {LinkHours} hours. If you didn’t create an Invoiceflow account, ignore this email and nothing will happen.");

        var text = $"""
            Hi {first},

            Confirm this is your email address, and you can start sending invoices:
            {link}

            This link works for {LinkHours} hours. If you didn't create an Invoiceflow account, ignore this email and nothing will happen.
            """;

        return new EmailMessage(user.Email!, InvoiceEmail.OneLine(user.FullName), "Verify your email for Invoiceflow", html, text);
    }

    public static EmailMessage Reset(ApplicationUser user, string link)
    {
        var first = FirstName(user);

        var html = InvoiceEmail.Page("Invoiceflow", "Reset your password",
            InvoiceEmail.P($"Hi {InvoiceEmail.H(first)},") +
            InvoiceEmail.P("Someone asked to reset the password for your Invoiceflow account. If it was you, choose a new one below."),
            link, "Choose a new password",
            "This link works once, for 1 hour. If you didn’t ask for this, ignore this email: your password stays the same.");

        var text = $"""
            Hi {first},

            Someone asked to reset the password for your Invoiceflow account. If it was you, choose a new one here:
            {link}

            This link works once, for 1 hour. If you didn't ask for this, ignore this email: your password stays the same.
            """;

        return new EmailMessage(user.Email!, InvoiceEmail.OneLine(user.FullName), "Reset your Invoiceflow password", html, text);
    }

    public static EmailMessage NewSignIn(ApplicationUser user, string device, string? ip, DateTime when, string resetLink)
    {
        var first = FirstName(user);
        var at = DateTime.SpecifyKind(when, DateTimeKind.Utc).ToString("MMMM d, yyyy 'at' HH:mm 'UTC'", CultureInfo.InvariantCulture);
        var where = ip is null ? device : $"{device}, IP address {ip}";

        var html = InvoiceEmail.Page("Invoiceflow", "New sign-in to your account",
            InvoiceEmail.P($"Hi {InvoiceEmail.H(first)},") +
            InvoiceEmail.P($"Your Invoiceflow account was just signed in to from a browser it hasn’t used before: <strong>{InvoiceEmail.H(where)}</strong>, on {at}.") +
            InvoiceEmail.P("If that was you, there’s nothing to do."),
            resetLink, "It wasn’t me: reset my password",
            "Resetting your password signs you out everywhere. You can also see and sign out every device under Security in Invoiceflow.");

        var text = $"""
            Hi {first},

            Your Invoiceflow account was just signed in to from a browser it hasn't used before: {where}, on {at}.

            If that was you, there's nothing to do. If it wasn't, reset your password now (this signs you out everywhere):
            {resetLink}
            """;

        return new EmailMessage(user.Email!, InvoiceEmail.OneLine(user.FullName), "New sign-in to Invoiceflow", html, text);
    }

    // To someone who may not have an account yet, so no first name: who invited them, to what, and as what
    public static EmailMessage Invite(string to, string inviter, string account, string role, string link)
    {
        var (asWhat, canDo) = role == TeamRoles.Accountant
            ? ("an accountant", "create, send and download invoices, and manage clients")
            : ("a viewer", "see invoices, clients and payments, without changing anything");
        var who = InvoiceEmail.OneLine(inviter);
        var where = InvoiceEmail.OneLine(account);

        var html = InvoiceEmail.Page("Invoiceflow", $"Join {InvoiceEmail.H(where)} on Invoiceflow",
            InvoiceEmail.P($"{InvoiceEmail.H(who)} invited you to join <strong>{InvoiceEmail.H(where)}</strong> as {asWhat}. You’ll be able to {canDo}.") +
            InvoiceEmail.P("To accept, sign in with this email address (or create an account with it first), then open the link."),
            link, "Accept invite",
            $"This link works once, for {InviteDays} days, and only for {InvoiceEmail.H(to)}. If you weren’t expecting it, ignore this email and nothing will happen.");

        var text = $"""
            {who} invited you to join {where} on Invoiceflow as {asWhat}. You'll be able to {canDo}.

            To accept, sign in with this email address (or create an account with it first), then open this link:
            {link}

            This link works once, for {InviteDays} days, and only for {to}. If you weren't expecting it, ignore this email and nothing will happen.
            """;

        return new EmailMessage(to, "", $"{who} invited you to {where} on Invoiceflow", html, text);
    }
    static string FirstName(ApplicationUser user) =>
        user.FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "there";
}