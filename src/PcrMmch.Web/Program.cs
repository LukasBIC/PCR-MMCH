using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;

// Healthcheck pro Docker se vyhodnocuje dřív, než se sestaví aplikace (nepotřebuje DB ani konfiguraci).
if (args.Length > 0 && args[0] == "healthcheck")
    return await CliCommands.HealthcheckAsync();

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

// Bez hlavičky „Server: Kestrel“ – neprozrazuje technologii backendu (bezpečnostní kontrola 16. 12. 2026, bod K3).
builder.Services.Configure<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>(o => o.AddServerHeader = false);

// --- Konfigurace -------------------------------------------------------------------------------
builder.Services.Configure<BrandingOptions>(cfg.GetSection(BrandingOptions.Section));
builder.Services.AddOptions<StorageOptions>().Bind(cfg.GetSection(StorageOptions.Section))
    .Validate(o => o.UnsupportedExtensions.Length == 0,
        $"Storage:AllowedExtensions obsahuje nepodporovanou příponu; podporované jsou {string.Join(", ", StorageOptions.SupportedExtensions)}.")
    .ValidateOnStart();
builder.Services.AddOptions<AccessOptions>().Bind(cfg.GetSection(AccessOptions.Section))
    // Překlep v ACCESS_PCR_VISIBILITY nesmí tiše změnit viditelnost – aplikace nenastartuje.
    .Validate(o => o.PcrVisibility is { } v && new[] { "Own", "Unit", "Organization" }.Contains(v, StringComparer.OrdinalIgnoreCase),
        "Access:PcrVisibility musí být Own, Unit nebo Organization.")
    .ValidateOnStart();
builder.Services.Configure<NotificationOptions>(cfg.GetSection(NotificationOptions.Section));
builder.Services.Configure<SmtpOptions>(cfg.GetSection(SmtpOptions.Section));
builder.Services.AddOptions<FilingOptions>().Bind(cfg.GetSection(FilingOptions.Section))
    .Validate(f => f.MaxAttachmentMb is >= 1 and <= 100, "Filing:MaxAttachmentMb musí být 1–100.").ValidateOnStart();
builder.Services.AddOptions<ShredOptions>().Bind(cfg.GetSection(ShredOptions.Section))
    .Validate(o => o.DefaultYears is >= 1 and <= ShredOptions.MaxDefaultYears,
        $"Shred:DefaultYears (SHRED_DEFAULT_YEARS) musí být 1–{ShredOptions.MaxDefaultYears} let.")
    .ValidateOnStart();
builder.Services.Configure<ProtocolOptions>(cfg.GetSection(ProtocolOptions.Section));
builder.Services.Configure<SecurityOptions>(cfg.GetSection(SecurityOptions.Section));
builder.Services.Configure<HelpOptions>(cfg.GetSection(HelpOptions.Section));
builder.Services.Configure<SealOptions>(cfg.GetSection(SealOptions.Section));
builder.Services.Configure<AntivirusOptions>(cfg.GetSection(AntivirusOptions.Section));

var storage = cfg.GetSection(StorageOptions.Section).Get<StorageOptions>() ?? new StorageOptions();
var security = cfg.GetSection(SecurityOptions.Section).Get<SecurityOptions>() ?? new SecurityOptions();
// Příkaz migrate úložiště nepotřebuje (služba migrate nemá /data připojené – zná jen DB).
if (!(args.Length > 0 && args[0] == "migrate"))
    StorageInitializer.EnsureDirectories(storage);

// --- Databáze ----------------------------------------------------------------------------------
var connectionString = cfg.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Chybí ConnectionStrings:Default (proměnná ConnectionStrings__Default).");
builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
builder.Services.Configure<DatabaseOptions>(cfg.GetSection(DatabaseOptions.Section));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AuditThrottle>();
builder.Services.AddLoginRateLimiting(security);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<CaseAccessService>();
builder.Services.AddScoped<UploadService>();
builder.Services.AddSingleton<IFreeSpaceProbe, DriveFreeSpaceProbe>();
builder.Services.AddScoped<StorageUsageService>();
builder.Services.AddHostedService<UploadCleanupService>();
// Antivirová kontrola (ClamAV) – fronta „Kontroluje se“ zpracovávaná na pozadí (docs/ANTIVIR.md).
builder.Services.AddSingleton<PcrMmch.Web.Services.Antivirus.ClamdClient>();
builder.Services.AddSingleton<PcrMmch.Web.Services.Antivirus.AntivirusSignal>();
builder.Services.AddSingleton<PcrMmch.Web.Services.Antivirus.AntivirusStatusService>();
builder.Services.AddScoped<PcrMmch.Web.Services.Antivirus.AntivirusScanner>();
builder.Services.AddHostedService<PcrMmch.Web.Services.Antivirus.AntivirusWorker>();
builder.Services.AddScoped<PcrMmch.Web.Services.Handovers.SubmissionService>();
builder.Services.AddScoped<MmchCaseService>();
builder.Services.AddScoped<StorageVerifier>();
builder.Services.AddScoped<PcrMmch.Web.Services.Admin.UserAdminService>();
builder.Services.AddScoped<PcrMmch.Web.Services.Admin.PcrUnitService>();
builder.Services.AddScoped<PcrMmch.Web.Services.Mail.FilingService>();
builder.Services.AddScoped<PcrMmch.Web.Services.Admin.RetentionService>();
builder.Services.AddScoped<PcrMmch.Web.Services.Admin.ShredJob>();
builder.Services.AddScoped<PcrMmch.Web.Services.Admin.TestCasePurge>();
builder.Services.AddHostedService<PcrMmch.Web.Services.Admin.ShredWorker>();
builder.Services.AddScoped<PcrMmch.Web.Services.Mail.OutboxService>();
builder.Services.AddSingleton<PcrMmch.Web.Services.Mail.IMailTransport, PcrMmch.Web.Services.Mail.ConfiguredMailTransport>();
builder.Services.AddSingleton<PcrMmch.Web.Services.Mail.OutboxSignal>();
// Elektronická pečeť PAdES (certifikát se načte při startu webu); TSA jen při Seal:TsaUrl.
builder.Services.AddSingleton<PcrMmch.Web.Services.Handovers.SealService>();
builder.Services.AddSingleton<PcrMmch.Web.Services.Handovers.TsaTrust>();
builder.Services.AddHttpClient(PcrMmch.Web.Services.Handovers.SealService.TsaHttpClient)
    .ConfigurePrimaryHttpMessageHandler(sp => sp.GetRequiredService<PcrMmch.Web.Services.Handovers.TsaTrust>().CreateHandler());
builder.Services.AddHostedService<PcrMmch.Web.Services.Mail.OutboxWorker>();

// --- Identity ----------------------------------------------------------------------------------
builder.Services
    .AddIdentity<AppUser, AppRole>(o =>
    {
        o.User.RequireUniqueEmail = false;
        o.SignIn.RequireConfirmedAccount = false;
        // Pravidla hesel (ZoKB) kontroluje jen ZokbPasswordValidator – výchozí validátor Identity je odebrán níže.
        o.Password.RequiredLength = PcrMmch.Web.Services.Security.PasswordPolicy.MinLength;
        o.Password.RequireNonAlphanumeric = false;
        o.Password.RequireDigit = false;
        o.Password.RequireLowercase = false;
        o.Password.RequireUppercase = false;
        o.Password.RequiredUniqueChars = 1;
        o.Lockout.AllowedForNewUsers = true;
        o.Lockout.MaxFailedAccessAttempts = security.MaxFailedLogins;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(security.LockoutMinutes);
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>()
    .AddSignInManager<ActiveUserSignInManager>()
    .AddDefaultTokenProviders()
    .AddUserManager<PcrMmch.Web.Services.Security.AppUserManager>();
builder.Services.RemoveAll<IPasswordValidator<AppUser>>();
builder.Services.AddScoped<IPasswordValidator<AppUser>, PcrMmch.Web.Services.Security.ZokbPasswordValidator>();

builder.Services.Configure<SecurityStampValidatorOptions>(o =>
{
    o.ValidationInterval = TimeSpan.FromMinutes(1);
    // Při obnově principalu (kontrola security stampu) přenést čas přihlášení – jinak by absolutní limit „omládl“.
    o.OnRefreshingPrincipal = ctx =>
    {
        if (ctx.CurrentPrincipal?.FindFirst(AppClaims.AuthTime) is { } t && ctx.NewPrincipal?.Identity is System.Security.Claims.ClaimsIdentity id
            && !id.HasClaim(c => c.Type == AppClaims.AuthTime))
            id.AddClaim(new System.Security.Claims.Claim(AppClaims.AuthTime, t.Value));
        return Task.CompletedTask;
    };
});

var cookieSecure = security.RequireHttpsCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "pcrmmch.auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = cookieSecure;
    o.ExpireTimeSpan = TimeSpan.FromMinutes(security.SessionIdleMinutes);
    o.SlidingExpiration = true;
    o.LoginPath = "/Account/Login";
    o.LogoutPath = "/Account/Logout";
    o.AccessDeniedPath = "/Account/AccessDenied";
    o.Events.OnValidatePrincipal = SessionLifetime.ValidateAsync; // absolutní limit, pak kontrola security stampu
});
builder.Services.AddAntiforgery(o =>
{
    o.Cookie.Name = "pcrmmch.af";
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = cookieSecure;
});

builder.Services.Configure<Microsoft.AspNetCore.Mvc.CookieTempDataProviderOptions>(o =>
{
    o.Cookie.Name = "pcrmmch.msg";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = cookieSecure;
    o.Cookie.IsEssential = true;
});

builder.Services.AddDataProtection()
    .SetApplicationName("PcrMmch")
    .PersistKeysToFileSystem(new DirectoryInfo(storage.KeysDir));

// Výchozí stav: každá stránka vyžaduje přihlášení; výjimky jsou explicitně [AllowAnonymous].
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(Roles.Admin, p => p.RequireRole(Roles.Admin))
    .AddPolicy(Roles.Pcr, p => p.RequireRole(Roles.Pcr))
    .AddPolicy(Roles.Mmch, p => p.RequireRole(Roles.Mmch));

// Čeština v HTML jako znaky, ne jako číselné entity (&#x159;).
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(o =>
    o.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));

builder.Services.AddRazorPages(o =>
{
    o.Conventions.AllowAnonymousToPage("/Account/Login");
    o.Conventions.AddPageApplicationModelConvention("/Account/Login",
        m => m.EndpointMetadata.Add(new Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute(LoginRateLimiting.Policy)));
    o.Conventions.AllowAnonymousToPage("/Account/AccessDenied");
    o.Conventions.AllowAnonymousToPage("/Error");
    // Nápověda: část o přihlášení a časté dotazy i bez přihlášení; obsah pro role jen přihlášeným (řeší stránka).
    o.Conventions.AllowAnonymousToPage("/Napoveda/Index");
    // Role na úrovni složek; jemnější pravidla (viditelnost, zamčení) řeší CaseAccessService.
    o.Conventions.AuthorizeFolder("/Pcr", Roles.Pcr);
    o.Conventions.AuthorizeFolder("/Mmch", Roles.Mmch);
    o.Conventions.AuthorizeFolder("/Admin", Roles.Admin);
});

// --- Reverzní proxy ----------------------------------------------------------------------------
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.ForwardLimit = 1;
    o.KnownProxies.Clear();
    o.KnownIPNetworks.Clear();
    foreach (var cidr in security.TrustedProxyNetworks)
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
});

// --- Healthchecky ------------------------------------------------------------------------------
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("database", tags: ["ready"])
    .AddCheck<MigrationsHealthCheck>("migrations", tags: ["ready"])
    .AddCheck<StorageHealthCheck>("storage", tags: ["ready"]);

var app = builder.Build();

// Jednorázové příkazy (migrate, create-admin, create-user) – webový server se nespouští.
if (CliCommands.IsCliCommand(args))
    return await CliCommands.RunAsync(app.Services, args);

// Kontrola certifikátu pečeti hned při startu (chyba = hláška v logu bez hesla, aplikace běží dál bez pečeti).
app.Services.GetRequiredService<PcrMmch.Web.Services.Handovers.SealService>();

// Antivir zapnutý: soubory „Nekontrolováno“ (z doby bez antiviru) zařadit ke kontrole dřív, než aplikace začne obsluhovat
// požadavky – nezkontrolovaný soubor se tak nikdy neuvolní ke stažení ani k odeslání.
if (app.Services.GetRequiredService<IOptions<AntivirusOptions>>().Value.Enabled)
{
    try
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PcrMmch.Web.Services.Antivirus.AntivirusScanner>().RequeueNotScannedAsync();
    }
    catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException)
    {
        app.Logger.LogError("Antivir: soubory „Nekontrolováno“ se při startu nepodařilo zařadit ke kontrole ({Error}); zkusí se na pozadí.", ex.Message);
    }
}

// --- Pipeline ----------------------------------------------------------------------------------
app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error");
app.UseSecurityHeaders();
app.UseStatusCodePagesWithReExecute("/Error", "?code={0}");

app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseForcePasswordChange();
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
    // Verze bez dalších detailů (endpoint je anonymní).
    ResponseWriter = (ctx, report) => ctx.Response.WriteAsJsonAsync(new
    {
        status = report.Status.ToString(), version = AppVersion.Version, revision = AppVersion.Revision, display = AppVersion.Display,
    }),
}).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = c => c.Tags.Contains("ready"),
    ResultStatusCodes =
    {
        [HealthStatus.Healthy] = StatusCodes.Status200OK,
        [HealthStatus.Degraded] = StatusCodes.Status200OK,
        [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
    },
}).AllowAnonymous();

app.MapStaticAssets().AllowAnonymous();
app.MapBranding();
app.MapAttachmentEndpoints();
app.MapMmchFileEndpoints();
app.MapHelpGuides();
app.MapRazorPages().WithStaticAssets();

app.Run();
return 0;

/// <summary>Připravenost vyžaduje aplikované migrace – aplikace je při startu sama nespouští.</summary>
public class MigrationsHealthCheck(AppDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        return pending.Count == 0
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy($"Neaplikované migrace: {pending.Count}. Spusťte příkaz 'migrate'.");
    }
}

public partial class Program;
