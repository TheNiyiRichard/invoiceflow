using System.Threading.RateLimiting;
using Invoiceflow.Api.Auth;
using Invoiceflow.Api.Data;
using Invoiceflow.Api.Jobs;
using Invoiceflow.Api.Models;
using Invoiceflow.Api.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Invoiceflow.Api.Mail;
using Microsoft.AspNetCore.Authentication.Cookies;
using Invoiceflow.Api.Audit;
using Invoiceflow.Api.Hosting;

var builder = WebApplication.CreateBuilder(args);
// QuestPDF: free Community licence (individuals and businesses under $1M a year)
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

// Security: don't tell the world which web server we run
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

builder.Services.AddControllers();
// Viewers: every DTO field is left out of their JSON unless it's marked [ViewerSafe] (Auth/ViewerMasking.cs)
builder.Services.AddOptions<Microsoft.AspNetCore.Mvc.JsonOptions>()
    .Configure<IHttpContextAccessor>((o, http) => ViewerMasking.Apply(o.JsonSerializerOptions, http));
builder.Services.AddOpenApi();

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Connection string 'Default' missing. Set it with dotnet user-secrets.");

// Signs payment links. A secret, so it lives in user-secrets like the connection string, never in git.
var paymentLinkKey = PaymentLinks.ReadKey(builder.Configuration["PaymentLinks:Key"]);
var webUrl = builder.Configuration["App:WebUrl"]
    ?? throw new InvalidOperationException("App:WebUrl missing. Set it in appsettings.json.");

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<RecoveryCodes>();
builder.Services.AddScoped<Sessions>();
builder.Services.AddScoped<AuditLog>();
// Seals each audit entry to the one before it, with its own key (never the payment-link key)
builder.Services.AddSingleton(new AuditChain(AuditChain.ReadKey(builder.Configuration)));
// Encrypts sensitive fields at rest (client email and address, authenticator secrets) with its own key
builder.Services.AddSingleton(new FieldCipher(FieldCipher.ReadKey(builder.Configuration)));
builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlServer(connectionString));

builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddIdentityCookies();

builder.Services.AddAuthorization(o =>
{
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    // Emailing someone else (invoices, reminders, invites) also needs a verified email address
    o.AddPolicy(VerifiedEmailRequirement.Policy, p => p.RequireAuthenticatedUser().AddRequirements(new VerifiedEmailRequirement()));
    // Team roles: reading needs only sign-in, changes need Owner or Accountant, the team and audit log need Owner
    o.AddPolicy(TeamPolicies.CanEdit, p => p.RequireAuthenticatedUser().AddRequirements(new TeamRoleRequirement(TeamRoles.Owner, TeamRoles.Accountant)));
    o.AddPolicy(TeamPolicies.Owner, p => p.RequireAuthenticatedUser().AddRequirements(new TeamRoleRequirement(TeamRoles.Owner)));
});
builder.Services.AddScoped<IAuthorizationHandler, VerifiedEmailHandler>();
builder.Services.AddSingleton<IAuthorizationHandler, TeamRoleHandler>();

builder.Services.AddIdentityCore<ApplicationUser>(o =>
{
    o.User.RequireUniqueEmail = true;
    o.Password.RequiredLength = 15;
    o.Password.RequiredUniqueChars = 4;
    o.Password.RequireDigit = false;
    o.Password.RequireLowercase = false;
    o.Password.RequireUppercase = false;
    o.Password.RequireNonAlphanumeric = false;

    o.Lockout.AllowedForNewUsers = true;
    o.Lockout.MaxFailedAccessAttempts = 5;
    o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    // Reset links use their own provider (1 hour), not the default one (24 hours)
    o.Tokens.PasswordResetTokenProvider = PasswordResetTokenOptions.Provider;
    // Authenticator codes: each one works once, ±30 seconds
    o.Tokens.AuthenticatorTokenProvider = OneTimeAuthenticatorTokenProvider.Provider;
})
    .AddEntityFrameworkStores<AppDbContext>()
    .AddUserStore<EncryptedUserStore>() // the same store, but the authenticator secret is encrypted before it's saved
    .AddClaimsPrincipalFactory<TeamClaimsFactory>() // + which account you work in, and your role there
    .AddPasswordValidator<CommonPasswordValidator>()
    .AddSignInManager<AppSignInManager>() // Identity's sign-in + a session per browser
    .AddDefaultTokenProviders() // email verification links (24 hours)
    .AddTokenProvider<PasswordResetTokenProvider>(PasswordResetTokenOptions.Provider) // password reset links (1 hour)
    .AddTokenProvider<OneTimeAuthenticatorTokenProvider>(OneTimeAuthenticatorTokenProvider.Provider); // authenticator codes

// Verification links work for 24 hours. Each one is tied to its account, so it can't verify anyone else.
builder.Services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromHours(AccountEmail.LinkHours));

// Each signed-in browser re-checks its account once a minute. A password reset changes the account's
// security stamp, so every old session is signed out within a minute. (Tests re-check on every request.)
builder.Services.Configure<SecurityStampValidatorOptions>(o =>
{
    o.ValidationInterval = TimeSpan.FromSeconds(builder.Configuration.GetValue("Auth:SessionRecheckSeconds", 60));
    // The re-check rebuilds the sign-in from the database: carry over which session it is and how they signed in
    o.OnRefreshingPrincipal = ctx =>
    {
        var carry = ctx.CurrentPrincipal?.Claims
            .Where(c => c.Type is Sessions.ClaimType or "amr")
            .Select(c => new Claim(c.Type, c.Value)).ToList() ?? [];
        (ctx.NewPrincipal?.Identity as ClaimsIdentity)?.AddClaims(carry);
        return Task.CompletedTask;
    };
});

builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "__Host-invoiceflow";
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
    o.SlidingExpiration = false;
    // An API answers 401/403 instead of redirecting to a login page
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    // Every request: this browser's session must still exist (signed out from another device = out now),
    // then Identity's own security stamp check
    o.Events.OnValidatePrincipal = async ctx =>
    {
        if (!await ctx.HttpContext.RequestServices.GetRequiredService<Sessions>().ValidateAsync(ctx)) return;
        await SecurityStampValidator.ValidatePrincipalAsync(ctx);
    };
});

// "Password was right, now the code": remembers who you are for 5 minutes, and that's all it can do
builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, o =>
{
    o.Cookie.Name = "__Host-invoiceflow-2fa";
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.ExpireTimeSpan = TimeSpan.FromMinutes(5);
});
// "Trust this device for 30 days": skips the code, never the password. A password reset or turning 2FA
// off and on changes the security stamp, and every trusted device is forgotten.
builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorRememberMeScheme, o =>
{
    o.Cookie.Name = "__Host-invoiceflow-device";
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.ExpireTimeSpan = TimeSpan.FromDays(30);
    o.SlidingExpiration = false;
});

// Per IP address, per minute. Tests raise the sign-in limit, see ApiFactory.
var authPerMinute = builder.Configuration.GetValue("RateLimits:AuthPerMinute", 10);
var payPerMinute = builder.Configuration.GetValue("RateLimits:PayPerMinute", 30);
var sendPerHour = builder.Configuration.GetValue("RateLimits:SendPerHour", 20);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", ctx => PerIp(ctx, authPerMinute)); // login and register
    o.AddPolicy("pay", ctx => PerIp(ctx, payPerMinute));   // public payment links
    // Sending email: per signed-in user, so nobody can use Invoiceflow to spam people
    o.AddPolicy("send", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "signed-out",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = sendPerHour, Window = TimeSpan.FromHours(1), QueueLimit = 0 }));
});

static RateLimitPartition<string> PerIp(HttpContext ctx, int perMinute) =>
    RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

// Tagged, so each URL runs only its own check: a stopped job never makes the database look down
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>(tags: ["db"])
    .AddCheck<JobsHealthCheck>("jobs", tags: ["jobs"]);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<JobHeartbeat>();
builder.Services.AddSingleton(sp => new PaymentLinks(paymentLinkKey, webUrl, sp.GetRequiredService<TimeProvider>()));
// Email over SMTP. In development that's a Mailtrap sandbox, so nothing reaches a real inbox.
builder.Services.Configure<SmtpSettings>(builder.Configuration.GetSection("Smtp"));
builder.Services.AddSingleton<IMailer, SmtpMailer>();
// Card payments through Stripe: test keys only for now (user-secrets)
builder.Services.Configure<StripeSettings>(builder.Configuration.GetSection("Stripe"));
builder.Services.AddSingleton<IPaymentGateway, StripeGateway>();
// Checks Stripe's webhook signatures. Not replaced in tests: they sign their own webhooks, so the real check runs.
builder.Services.AddSingleton<StripeWebhooks>();
builder.Services.AddScoped<OverdueInvoices>();
// Tests run the check themselves with a fixed clock, so the hourly timer stays off there
if (!builder.Environment.IsEnvironment("Testing"))
    builder.Services.AddHostedService<OverdueInvoicesJob>();

// Once a browser has seen the site over HTTPS, it refuses plain HTTP for a year (not in development: localhost)
builder.Services.AddHsts(o => { o.MaxAge = TimeSpan.FromDays(365); o.IncludeSubDomains = true; });
var app = builder.Build();

app.UseSecurityHeaders(); // first, so every response carries them, errors included

// Values saved before Day 47 are plain text. Encrypt them once, before the first request reads anything.
// (Tests start from an empty database.)
if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    await FieldEncryption.EncryptLegacyRowsAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(),
        app.Services.GetRequiredService<FieldCipher>(), app.Logger);
}

// API docs only on my own machine, never in production
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous(); // /openapi/v1.json
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "Invoiceflow API v1");
        options.DocumentTitle = "Invoiceflow API";
    });
}

if (!app.Environment.IsDevelopment()) app.UseHsts();
app.UseHttpsRedirection();
app.UseAuthentication(); // first, so the send limit can tell users apart
app.UseRateLimiter();
app.UseAuthorization();
app.MapControllers();
// One word each (Healthy/Unhealthy) and no details. Signed out, because uptime monitors are.
app.MapHealthChecks("/api/health/db", new HealthCheckOptions { Predicate = c => c.Tags.Contains("db") }).AllowAnonymous();
app.MapHealthChecks("/api/health/jobs", new HealthCheckOptions { Predicate = c => c.Tags.Contains("jobs") }).AllowAnonymous();
app.Run();