using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services.Mail;

/// <summary>Doručení jedné zprávy. Výjimka = neúspěch, outbox pokus zopakuje.</summary>
public interface IMailTransport
{
    /// <summary>False = odesílání vypnuto (Smtp:Mode=None); zprávy zůstávají ve frontě.</summary>
    bool Enabled { get; }
    Task SendAsync(MimeMessage message, CancellationToken ct);
}

/// <summary>Vybírá transport podle Smtp:Mode (None / Pickup / Smtp).</summary>
public class ConfiguredMailTransport(IOptions<SmtpOptions> smtp, IOptions<StorageOptions> storage) : IMailTransport
{
    private SmtpOptions O => smtp.Value;
    private string Mode => O.Mode.Trim().ToLowerInvariant();

    public bool Enabled => Mode is "smtp" or "pickup";

    public async Task SendAsync(MimeMessage message, CancellationToken ct)
    {
        switch (Mode)
        {
            case "pickup":
                // Vývoj/test: .eml do adresáře, nikdy skutečným adresátům.
                var dir = storage.Value.MailDropDir;
                Directory.CreateDirectory(dir);
                var final = Path.Combine(dir, $"{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}.eml");
                var temp = final + ".tmp";
                await message.WriteToAsync(temp, ct);
                File.Move(temp, final);
                break;
            case "smtp":
                using (var client = new SmtpClient())
                {
                    client.Timeout = 30_000;
                    var security = O.Security.Trim().ToLowerInvariant() switch
                    {
                        "none" => SecureSocketOptions.None,
                        "sslonconnect" => SecureSocketOptions.SslOnConnect,
                        "auto" => SecureSocketOptions.Auto,
                        _ => SecureSocketOptions.StartTls,
                    };
                    await client.ConnectAsync(O.Host ?? throw new InvalidOperationException("Není nastaven poštovní (SMTP) server."), O.Port, security, ct);
                    if (!string.IsNullOrEmpty(O.UserName))
                        await client.AuthenticateAsync(O.UserName, O.Password ?? "", ct);
                    // Server hlásí limit velikosti (ESMTP SIZE) – větší zprávu ani nezkoušet, opakování nepomůže.
                    if (client.MaxSize > 0)   // 0 = server SIZE nehlásí
                    {
                        using var measure = new MimeKit.IO.MeasuringStream();
                        await message.WriteToAsync(measure, ct);
                        if (measure.Length > (long)client.MaxSize)
                        {
                            await client.DisconnectAsync(quit: true, ct);
                            throw new PermanentMailException($"Zpráva má {measure.Length / 1024} KB, SMTP server přijme nejvýše {client.MaxSize / 1024} KB.");
                        }
                    }
                    await client.SendAsync(new MailKit.Net.Smtp.SmtpSendRequest(message), ct);
                    await client.DisconnectAsync(quit: true, ct);
                }
                break;
            default:
                throw new InvalidOperationException("Odesílání e-mailů je vypnuto.");
        }
    }
}
