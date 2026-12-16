using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;
using PcrMmch.Web.Services.Mail;

namespace PcrMmch.Tests;

/// <summary>0.11.0: avíza o předání podle skupin MMCH, max. 1 e-mail na uživatele a případ.</summary>
public class GroupNoticeTests(AppFactory app) : IClassFixture<AppFactory>, IAsyncLifetime
{
    private AppUser _traffic = null!, _general = null!, _both = null!;

    public async Task InitializeAsync()
    {
        if (await app.Db(db => db.Users.AnyAsync(u => u.UserName == "sk.doprava"))) 
        {
            _traffic = await app.Db(db => db.Users.AsNoTracking().SingleAsync(u => u.UserName == "sk.doprava"));
            _general = await app.Db(db => db.Users.AsNoTracking().SingleAsync(u => u.UserName == "sk.obecne"));
            _both = await app.Db(db => db.Users.AsNoTracking().SingleAsync(u => u.UserName == "sk.obe"));
            return;
        }
        _traffic = await WithEmail(await app.CreateUserAsync("sk.doprava", Roles.Mmch, groups: MmchGroups.Traffic));
        _general = await WithEmail(await app.CreateUserAsync("sk.obecne", Roles.Mmch, groups: MmchGroups.General));
        _both = await WithEmail(await app.CreateUserAsync("sk.obe", Roles.Mmch, groups: MmchGroups.Traffic | MmchGroups.General));
        await WithEmail(await app.CreateUserAsync("sk.neaktivni", Roles.Mmch, active: false, groups: MmchGroups.Traffic));
        await WithEmail(await app.CreateUserAsync("sk.bezskupiny", Roles.Mmch, groups: MmchGroups.None));
        await WithEmail(await app.CreateUserAsync("sk.pcr", Roles.Pcr));
        await WithEmail(await app.CreateUserAsync("sk.admin", Roles.Admin));
        await app.CreateUserAsync("sk.bezmailu", Roles.Mmch, groups: MmchGroups.Traffic);
        // Dva účty se stejnou adresou (sdílená schránka) → jeden e-mail.
        await WithEmail(await app.CreateUserAsync("sk.sdilena1", Roles.Mmch, groups: MmchGroups.General), "sdilena@example.invalid");
        await WithEmail(await app.CreateUserAsync("sk.sdilena2", Roles.Mmch, groups: MmchGroups.General), "sdilena@example.invalid");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<AppUser> WithEmail(AppUser u, string? email = null)
    {
        email ??= u.UserName + "@example.invalid";
        await app.Db(db => db.Users.Where(x => x.Id == u.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.Email, email)));
        u.Email = email;
        return u;
    }

    private Task<List<OutboxEmail>> Mails(Guid caseId) =>
        app.Db(db => db.OutboxEmails.AsNoTracking().Where(m => m.CaseId == caseId && m.Kind == OutboxKind.Handover).ToListAsync());

    private static readonly string[] Excluded =
        ["sk.neaktivni@example.invalid", "sk.bezskupiny@example.invalid", "sk.pcr@example.invalid", "sk.admin@example.invalid"];

    [Fact]
    public async Task Dopravni_pripad_dostanou_jen_clenove_skupiny_dopravni_kazdy_jednou()
    {
        var (c, _, number) = await app.SubmittedOfKindAsync(OffenseKind.Traffic);
        var mails = await Mails(c.Id);
        Assert.Equal(["sk.doprava@example.invalid", "sk.obe@example.invalid"], mails.Select(m => m.To).Order());
        Assert.All(mails, m => Assert.NotNull(m.RecipientUserId));
        Assert.All(mails, m => Assert.Equal($"Nové předání videozáznamu {number}", m.Subject));
        Assert.All(mails, m => Assert.DoesNotContain(c.OffenderName, m.Body));
        Assert.Equal(_traffic.Id, mails.Single(m => m.To.StartsWith("sk.doprava")).RecipientUserId);
    }

    [Fact]
    public async Task Obecny_pripad_jde_skupine_obecne_a_sdilena_adresa_jen_jednou()
    {
        var (c, _, _) = await app.SubmittedOfKindAsync(OffenseKind.General);
        var to = (await Mails(c.Id)).Select(m => m.To).Order().ToList();
        Assert.Equal(["sdilena@example.invalid", "sk.obe@example.invalid", "sk.obecne@example.invalid"], to);
    }

    [Fact]
    public async Task Neurceno_jde_obema_skupinam_bez_duplicit()
    {
        var owner = await app.CreateUserAsync($"sk.autor.{Guid.NewGuid():N}"[..18], Roles.Pcr);
        var c = await app.SeedCaseAsync(owner, OffenseKind.Unspecified, CaseStatus.Submitted);
        await app.WithScopeAsync(async sp =>
        {
            var n = await sp.GetRequiredService<OutboxService>().EnqueueHandoverNoticesAsync(c.Id, "PRE-2099-000901", DateTimeOffset.UtcNow, 1, OffenseKind.Unspecified);
            await sp.GetRequiredService<AppDbContext>().SaveChangesAsync();
            return n;
        });
        var to = (await Mails(c.Id)).Select(m => m.To).ToList();
        Assert.Equal(to.Count, to.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(["sdilena@example.invalid", "sk.doprava@example.invalid", "sk.obe@example.invalid", "sk.obecne@example.invalid"], to.Order());
        foreach (var x in Excluded) Assert.DoesNotContain(x, to);

        // Opakované zařazení stejného případu nikomu další e-mail nepošle.
        var again = await app.WithScopeAsync(sp => sp.GetRequiredService<OutboxService>()
            .EnqueueHandoverNoticesAsync(c.Id, "PRE-2099-000901", DateTimeOffset.UtcNow, 1, OffenseKind.Traffic, reassigned: true));
        Assert.Equal(0, again);
    }

    [Fact]
    public async Task Oprava_druhu_v_MMCH_posle_avizo_jen_nove_skupine()
    {
        var (c, _, number) = await app.SubmittedOfKindAsync(OffenseKind.Traffic);
        Assert.Equal(2, (await Mails(c.Id)).Count);
        var r = await app.WithScopeAsync(sp => sp.GetRequiredService<MmchCaseService>()
            .ChangeOffenseKindAsync(UploadClient.Principal(_both, Roles.Mmch), c.Id, OffenseKind.General, "syntetická oprava", 0));
        Assert.Equal(MmchResult.Ok, r.Item1);

        var added = (await Mails(c.Id)).Where(m => m.Subject.Contains("zařazeno do vaší skupiny")).ToList();
        Assert.Equal(["sdilena@example.invalid", "sk.obecne@example.invalid"], added.Select(m => m.To).Order());   // sk.obe už avízo má
        Assert.All(added, m => Assert.Contains(number, m.Subject));
        Assert.All(added, m => Assert.Contains("Obecný a ostatní", m.Body));
        Assert.All(added, m => Assert.DoesNotContain(c.OffenderName, m.Body));
    }

    [Fact]
    public async Task Detail_uzivatele_ukaze_avíza_ktera_dostava()
    {
        var (_, admin) = await app.AdminAsync();
        var both = await admin.GetStringAsync($"/Admin/Users/{_both.Id}");
        Assert.Contains("id=\"aviza-uzivatele\"", both);
        Assert.Contains("Avízo o novém předání", both);
        Assert.Contains("Dopravní, Obecný a ostatní, Neurčeno", both);
        Assert.Contains("Týdenní souhrn", both);
        Assert.Contains("Vaše heslo bylo změněno", both);

        var noMail = await app.Db(db => db.Users.AsNoTracking().SingleAsync(u => u.UserName == "sk.bezmailu"));
        Assert.Contains("Účet nemá e-mail", await admin.GetStringAsync($"/Admin/Users/{noMail.Id}"));
        var noGroup = await app.Db(db => db.Users.AsNoTracking().SingleAsync(u => u.UserName == "sk.bezskupiny"));
        Assert.Contains("Nemá žádnou skupinu MMCH", await admin.GetStringAsync($"/Admin/Users/{noGroup.Id}"));
    }

    [Fact]
    public async Task Souhrn_ke_skartaci_dostane_kazdy_jen_s_pripady_svych_skupin()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        ShredDigestItem[] items =
        [
            new("PRE-2099-000951", OffenseKind.Traffic, today.AddDays(3), CaseStatus.Received, false),
            new("PRE-2099-000952", OffenseKind.General, today.AddDays(4), CaseStatus.Received, false),
        ];
        var before = await app.Db(db => db.OutboxEmails.Select(m => m.Id).ToListAsync());
        await app.WithScopeAsync(async sp =>
        {
            await sp.GetRequiredService<OutboxService>().EnqueueShredDigestAsync(items, today, 30);
            return await sp.GetRequiredService<AppDbContext>().SaveChangesAsync();
        });
        var digests = await app.Db(db => db.OutboxEmails.AsNoTracking().Where(m => m.Kind == OutboxKind.ShredDigest && !before.Contains(m.Id)).ToListAsync());
        Assert.Equal(digests.Count, digests.Select(m => m.To).Distinct().Count());
        var t = digests.Single(m => m.To == "sk.doprava@example.invalid");
        Assert.Contains("PRE-2099-000951", t.Body);
        Assert.DoesNotContain("PRE-2099-000952", t.Body);
        var g = digests.Single(m => m.To == "sk.obecne@example.invalid");
        Assert.Contains("PRE-2099-000952", g.Body);
        Assert.DoesNotContain("PRE-2099-000951", g.Body);
        var b = digests.Single(m => m.To == "sk.obe@example.invalid");
        Assert.Contains("PRE-2099-000951", b.Body);
        Assert.Contains("PRE-2099-000952", b.Body);
        foreach (var x in Excluded) Assert.DoesNotContain(digests, m => m.To == x);
    }
}

/// <summary>Skupina bez příjemců: přehled administrátora upozorní; po doplnění uživatele upozornění zmizí.</summary>
public class GroupNoticeWarningTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Prehled_admina_upozorni_na_skupinu_bez_prijemcu()
    {
        var (_, admin) = await app.AdminAsync();
        var html = await admin.GetStringAsync("/");
        Assert.Contains("id=\"aviza-skupiny\"", html);
        Assert.Contains("avíza nedostane nikdo", html);

        var u = await app.CreateUserAsync("varovani.oba", Roles.Mmch, groups: MmchGroups.Traffic | MmchGroups.General);
        await app.Db(db => db.Users.Where(x => x.Id == u.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.Email, "varovani@example.invalid")));
        Assert.DoesNotContain("id=\"aviza-skupiny\"", await admin.GetStringAsync("/"));
        var outbox = await admin.GetStringAsync("/Admin/Outbox");
        Assert.Contains("varovani.oba", outbox);
        Assert.DoesNotContain("avíza nedostane nikdo", outbox);
    }
}

/// <summary>Záložní adresy (NOTIFY_*) jen pro skupinu bez členů.</summary>
public class GroupNoticeFallbackTests(MailPickupAppFactory app) : IClassFixture<MailPickupAppFactory>
{
    [Fact]
    public async Task Skupina_s_cleny_zalozni_adresy_nepouzije()
    {
        var u = await app.CreateUserAsync("zaloha.doprava", Roles.Mmch, groups: MmchGroups.Traffic);
        await app.Db(db => db.Users.Where(x => x.Id == u.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.Email, "zaloha.doprava@example.invalid")));
        var (t, _, _) = await app.SubmittedOfKindAsync(OffenseKind.Traffic);
        var (g, _, _) = await app.SubmittedOfKindAsync(OffenseKind.General);
        Assert.Equal(["zaloha.doprava@example.invalid"],
            await app.Db(db => db.OutboxEmails.Where(m => m.CaseId == t.Id).Select(m => m.To).ToListAsync()));
        Assert.Contains("mmch-avizo@example.invalid",
            await app.Db(db => db.OutboxEmails.Where(m => m.CaseId == g.Id).Select(m => m.To).ToListAsync()));

        var (_, admin) = await app.AdminAsync();
        Assert.Contains("avíza jdou na záložní adresy", await admin.GetStringAsync("/"));
    }
}
