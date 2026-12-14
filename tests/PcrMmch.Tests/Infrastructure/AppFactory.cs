using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests.Infrastructure;

/// <summary>
/// Dočasná databáze na skutečném PostgreSQL. Připojení k serveru (s právem CREATE DATABASE) dává
/// proměnná TEST_PG_ADMIN – nastavuje ji scripts/test.sh. Bez ní testy selžou, nepředstírají úspěch.
/// </summary>
public sealed class TestDatabase
{
    private readonly string _name = "t_" + Guid.NewGuid().ToString("N");
    private string AdminConnection =>
        Environment.GetEnvironmentVariable("TEST_PG_ADMIN")
        ?? throw new InvalidOperationException("Proměnná TEST_PG_ADMIN není nastavena – testy vyžadují PostgreSQL (spusťte scripts/test.sh).");

    public string ConnectionString { get; private set; } = "";

    public async Task CreateAsync()
    {
        await using var c = new NpgsqlConnection(AdminConnection);
        await c.OpenAsync();
        await using (var cmd = new NpgsqlCommand($"CREATE DATABASE \"{_name}\"", c))
            await cmd.ExecuteNonQueryAsync();
        ConnectionString = new NpgsqlConnectionStringBuilder(AdminConnection) { Database = _name }.ToString();
    }

    public async Task DropAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var c = new NpgsqlConnection(AdminConnection);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)", c);
        await cmd.ExecuteNonQueryAsync();
    }
}

/// <summary>Aplikace nad vlastní dočasnou databází a dočasným úložištěm.</summary>
public class AppFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string TestPassword = "Synteticke-Heslo-2026";

    public TestDatabase Db { get; } = new();
    public string StorageRoot { get; } = Path.Combine(Path.GetTempPath(), "pcrmmch-test-" + Guid.NewGuid().ToString("N"));
    protected virtual bool ApplyMigrations => true;
    protected virtual IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", Db.ConnectionString);
        builder.UseSetting("Storage:Root", StorageRoot);
        builder.UseSetting("Security:RequireHttpsCookies", "false");
        builder.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command", "None");
        foreach (var (k, v) in ExtraSettings)
            builder.UseSetting(k, v);
    }

    public async Task InitializeAsync()
    {
        await Db.CreateAsync();
        if (ApplyMigrations)
        {
            var code = await CliCommands.RunAsync(Services, ["migrate"], TextWriter.Null, TextWriter.Null);
            if (code != 0) throw new InvalidOperationException($"migrate skončil kódem {code}");
        }
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await Db.DropAsync();
        if (Directory.Exists(StorageRoot))
            Directory.Delete(StorageRoot, recursive: true);
    }

    public HttpClient CreateBrowser(string baseAddress = "http://localhost") =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
            BaseAddress = new Uri(baseAddress),
        });

    public async Task<AppUser> CreateUserAsync(string userName, string role, bool mustChangePassword = false, bool active = true)
    {
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser
        {
            UserName = userName,
            FullName = "Syntetický " + userName,
            IsActive = active,
            MustChangePassword = mustChangePassword,
            CreatedAt = DateTimeOffset.UtcNow,
            LockoutEnabled = true,
        };
        var res = await users.CreateAsync(user, TestPassword);
        Assert.True(res.Succeeded, string.Join("; ", res.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        return user;
    }

    public T WithScope<T>(Func<IServiceProvider, T> f)
    {
        using var scope = Services.CreateScope();
        return f(scope.ServiceProvider);
    }

    /// <summary>Scope zůstane platný, dokud se asynchronní operace nedokončí.</summary>
    public async Task<T> WithScopeAsync<T>(Func<IServiceProvider, Task<T>> f)
    {
        using var scope = Services.CreateScope();
        return await f(scope.ServiceProvider);
    }
}

public static class BrowserExtensions
{
    private static readonly Regex TokenRx = new("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"");

    public static async Task<string> GetTokenAsync(this HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        var m = TokenRx.Match(html);
        Assert.True(m.Success, $"Stránka {url} neobsahuje antiforgery token.");
        return m.Groups[1].Value;
    }

    public static async Task<HttpResponseMessage> PostFormAsync(this HttpClient client, string url, Dictionary<string, string> fields, string? tokenFrom = null)
    {
        fields["__RequestVerificationToken"] = await client.GetTokenAsync(tokenFrom ?? url);
        return await client.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    public static Task<HttpResponseMessage> LoginAsync(this HttpClient client, string userName, string password = AppFactory.TestPassword) =>
        client.PostFormAsync("/Account/Login", new() { ["Input.UserName"] = userName, ["Input.Password"] = password });
}

/// <summary>Aplikace nad prázdnou databází bez migrací (kontrola, že se migrace nespouští automaticky).</summary>
public class UnmigratedAppFactory : AppFactory
{
    protected override bool ApplyMigrations => false;
}

/// <summary>Produkční nastavení cookies (Secure) – klient komunikuje přes https.</summary>
public class SecureCookieAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings =>
        new Dictionary<string, string?> { ["Security:RequireHttpsCookies"] = "true" };
}
