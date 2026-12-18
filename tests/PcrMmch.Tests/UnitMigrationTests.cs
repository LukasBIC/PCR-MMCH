using Microsoft.EntityFrameworkCore;
using Npgsql;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;

namespace PcrMmch.Tests;

/// <summary>
/// Migrace 0.12.1 UtvaryPcr (vlastní databáze – dolů na 0.12.0 a zpět): z textu „Útvar“ uživatelů PČR vznikne
/// číselník (sjednocené mezery a velikost písmen), uživatelé a jejich případy se na něj napojí. Jen syntetická data.
/// </summary>
public class UnitMigrationTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task SqlAsync(string sql, params (string Name, object Value)[] ps)
    {
        await using var conn = new NpgsqlConnection(app.Db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        await cmd.ExecuteNonQueryAsync();
    }

    private Task MigrateAsync(string? target = null) => app.Db(async db =>
    {
        var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db);
        await migrator.MigrateAsync(target);
        return 0;
    });

    [Fact]
    public async Task Text_utvaru_se_prevede_na_ciselnik_a_pripady_dostanou_utvar_autora()
    {
        var a = await app.CreateUserAsync("pcr.mig.a", Roles.Pcr);
        var b = await app.CreateUserAsync("pcr.mig.b", Roles.Pcr);
        var c = await app.CreateUserAsync("pcr.mig.c", Roles.Pcr);
        var none = await app.CreateUserAsync("pcr.mig.none", Roles.Pcr);
        var mmch = await app.CreateUserAsync("mmch.mig", Roles.Mmch);
        var caseA = await app.SeedCaseAsync(a);
        var caseNone = await app.SeedCaseAsync(none);

        await MigrateAsync("20261218121433_Antivir");                  // stav 0.12.0: jen text útvaru
        await SqlAsync("UPDATE users SET unit = @u WHERE id = @id", ("u", "OOP  Syntetický   venkov "), ("id", a.Id));
        await SqlAsync("UPDATE users SET unit = @u WHERE id = @id", ("u", "oop syntetický venkov"), ("id", b.Id));
        await SqlAsync("UPDATE users SET unit = @u WHERE id = @id", ("u", "Syntetické OOP město"), ("id", c.Id));
        await SqlAsync("UPDATE users SET unit = @u WHERE id = @id", ("u", "   "), ("id", none.Id));
        await SqlAsync("UPDATE users SET unit = @u WHERE id = @id", ("u", "Syntetický odbor MMCH"), ("id", mmch.Id));
        await MigrateAsync();

        var units = await app.Db(db => db.PcrUnits.AsNoTracking().OrderBy(u => u.Name).ToListAsync());
        Assert.Equal(["OOP Syntetický venkov", "Syntetické OOP město"], units.Select(u => u.Name));
        var venkov = units[0].Id;
        var users = await app.Db(db => db.Users.AsNoTracking().Where(u => u.UserName!.Contains(".mig")).ToDictionaryAsync(u => u.UserName!));
        Assert.Equal((venkov, "OOP Syntetický venkov"), (users["pcr.mig.a"].UnitId!.Value, users["pcr.mig.a"].Unit));
        Assert.Equal(venkov, users["pcr.mig.b"].UnitId);
        Assert.Equal(units[1].Id, users["pcr.mig.c"].UnitId);
        Assert.Null(users["pcr.mig.none"].UnitId);
        Assert.Null(users["mmch.mig"].UnitId);                       // jen uživatelé PČR
        Assert.Equal("Syntetický odbor MMCH", users["mmch.mig"].Unit);

        Assert.Equal(venkov, (await app.GetCaseAsync(caseA.Id))!.PcrUnitId);
        Assert.Null((await app.GetCaseAsync(caseNone.Id))!.PcrUnitId);
    }
}
