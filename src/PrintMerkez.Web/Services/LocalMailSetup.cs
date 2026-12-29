using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using PrintMerkez.Core;

namespace PrintMerkez.Web.Services;

[SupportedOSPlatform("windows")]
public static class LocalMailSetup
{
    public static IDataProtector Protector(string root, IConfiguration config)
    {
        var keys = new DirectoryInfo(Path.Combine(root, "App_Data", "LocalMailKeys"));
        return DataProtectionProvider.Create(keys, builder => builder.ProtectKeysWithDpapi())
            .CreateProtector("PrintMerkez.LocalMail.v1", config["Mail:Host"]!, config["Mail:Port"]!,
                config["Mail:Security"]!, config["Mail:Username"]!, config["Mail:From"]!);
    }

    public static async Task<int> ConfigureAsync(string root)
    {
        if (Console.IsInputRedirected) return Fail("Parola yalnızca etkileşimli terminalde girilebilir.");
        var path = Path.Combine(root, "appsettings.Local.json");
        if (!File.Exists(path)) return Fail("Önce yerel SMTP ayarlarını tanımlayın.");
        var original = await File.ReadAllTextAsync(path);
        var settings = JsonNode.Parse(original);
        var config = new ConfigurationBuilder().AddJsonFile(path).Build();
        var host = config["Mail:Host"];
        var user = config["Mail:Username"];
        if (settings?["Mail"] is not JsonObject mail || string.IsNullOrWhiteSpace(host) ||
            !NotificationLabels.IsEmail(user) || !string.Equals(config["Mail:From"], user, StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(config["Mail:Port"], out var port) || port is < 1 or > 65535 ||
            config["Mail:Security"] != "StartTls" || mail.ContainsKey("Password"))
            return Fail("Yerel kurulum için STARTTLS, sunucu, port ve aynı kullanıcı/gönderen adresi gerekli. Ayarlara parola yazmayın.");

        Console.WriteLine($"SMTP sunucusu {host}:{port} (STARTTLS) • Hesap {user}");
        Console.Write("SMTP parolasını girin. Karakterler görünmez. İptal için Esc tuşuna basın. ");
        var password = ReadPassword();
        Console.WriteLine();
        if (string.IsNullOrEmpty(password)) return Fail("İşlem iptal edildi.");
        try
        {
            using var client = UsageMailSender.CreateClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await client.ConnectAsync(host, port, SecureSocketOptions.StartTls, timeout.Token);
            await client.AuthenticateAsync(user!, password, timeout.Token);
            await client.DisconnectAsync(true, timeout.Token);
        }
        catch (AuthenticationException)
        {
            return Fail("Oturum açılamadı. Hesap bilgilerini ve SMTP AUTH/OAuth2 gereksinimini e-posta yöneticinize doğrulatın.");
        }
        catch (Exception)
        {
            return Fail("SMTP bağlantısı veya güvenli oturum doğrulanamadı. Ayarlar değiştirilmedi.");
        }

        Console.WriteLine("Oturum doğrulandı. Test e-postası gönderilmedi.");
        Console.Write("Yöneticilere gerçek e-posta gönderimini etkinleştirmek için EVET yazın. ");
        if (!string.Equals(Console.ReadLine()?.Trim(), "EVET", StringComparison.OrdinalIgnoreCase))
            return Fail("Ayarlar değiştirilmedi.");

        var temporary = Path.Combine(root, "App_Data", Path.GetRandomFileName());
        try
        {
            var protector = Protector(root, config);
            var encrypted = protector.Protect(password);
            if (protector.Unprotect(encrypted) != password) return Fail("Yerel parola kaydı doğrulanamadı.");
            mail["ProtectedPassword"] = encrypted;
            mail["Mode"] = "Smtp";
            await File.WriteAllTextAsync(temporary, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            if (await File.ReadAllTextAsync(path) != original)
                return Fail("Ayarlar kurulum sırasında değişti. Lütfen tekrar deneyin.");
            File.Replace(temporary, path, null);
            return 0;
        }
        catch (Exception)
        {
            return Fail("Yerel SMTP ayarları kaydedilemedi.");
        }
        finally { File.Delete(temporary); }
    }

    private static string? ReadPassword()
    {
        var buffer = new char[1024];
        var count = 0;
        try
        {
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Escape) return null;
                if (key.Key == ConsoleKey.Enter) return new string(buffer, 0, count);
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (count > 0) count--;
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    if (count == buffer.Length) return null;
                    buffer[count++] = key.KeyChar;
                }
            }
        }
        finally { Array.Clear(buffer); }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
