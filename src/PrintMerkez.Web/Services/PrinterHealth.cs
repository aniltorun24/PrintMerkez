using System.Net;
using System.Text.Json;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Microsoft.EntityFrameworkCore;
using PrintMerkez.Core;
using PrintMerkez.Web.Data;

namespace PrintMerkez.Web.Services;

public sealed record HealthValue(string Oid, long? Number = null, string? Text = null, string? Hex = null);
public sealed record HealthItem(string Name, string Value);
public sealed record HealthReading(string Status, long? Counter, string CounterUnit, List<HealthItem> Supplies,
    List<HealthItem> Trays, List<HealthItem> Alerts);
public sealed class HealthProfile
{
    public int PrinterId { get; set; }
    public string Address { get; set; } = "";
    public string CommunityFile { get; set; } = "";
}
public interface IPrinterHealthReader { Task<HealthReading> ReadAsync(HealthProfile profile, CancellationToken ct); }

public static class HealthDecoder
{
    public static HealthReading Decode(IReadOnlyList<HealthValue> values)
    {
        long? Number(string oid) => values.FirstOrDefault(v => v.Oid == oid)?.Number;
        string? Text(string oid) => values.FirstOrDefault(v => v.Oid == oid)?.Text;
        IEnumerable<string> Indices(string root) => values.Where(v => v.Oid.StartsWith(root + ".", StringComparison.Ordinal))
            .Select(v => v.Oid[(root.Length + 1)..]).Distinct();
        var device = Indices("1.3.6.1.2.1.25.3.5.1.1").FirstOrDefault();
        var status = Number("1.3.6.1.2.1.25.3.5.1.1." + device) switch
        { 3 => "Hazır / beklemede", 4 => "Yazdırıyor", 5 => "Isınıyor", _ => "Durum bilinmiyor" };
        var errors = values.FirstOrDefault(v => v.Oid == "1.3.6.1.2.1.25.3.5.1.2." + device)?.Hex;
        var alerts = new List<HealthItem>();
        if (errors is not null)
        {
            var bytes = Convert.FromHexString(errors);
            string[] names = ["Kâğıt az", "Kâğıt yok", "Toner az", "Toner yok", "Kapak açık", "Kâğıt sıkışması", "Çevrimdışı", "Servis gerekiyor", "Tepsi eksik", "Çıkış tepsisi eksik", "Sarf malzemesi eksik", "Çıkış tepsisi dolmak üzere", "Çıkış tepsisi dolu", "Giriş tepsisi boş", "Bakım gerekiyor"];
            for (var bit = 0; bit < names.Length && bit / 8 < bytes.Length; bit++)
                if ((bytes[bit / 8] & (128 >> (bit % 8))) != 0) alerts.Add(new(names[bit], "Cihaz hata bayrağı"));
            if (bytes.Any(b => b != 0)) status = "Cihaz uyarı bildiriyor";
        }
        foreach (var index in Indices("1.3.6.1.2.1.43.18.1.1.7"))
        {
            var code = Number("1.3.6.1.2.1.43.18.1.1.7." + index);
            var description = Text("1.3.6.1.2.1.43.18.1.1.8." + index);
            alerts.Add(new(string.IsNullOrWhiteSpace(description) ? $"Cihaz bildirim kodu: {code}" : description, "Cihazın uyarı tablosu; geçmiş/geçici bildirim içerebilir"));
        }
        var supplies = new List<HealthItem>();
        foreach (var index in Indices("1.3.6.1.2.1.43.11.1.1.5"))
        {
            var prefix = "1.3.6.1.2.1.43.11.1.1.";
            var name = Text(prefix + "6." + index);
            if (string.IsNullOrWhiteSpace(name)) name = Number(prefix + "5." + index) == 3 ? "Toner" : "Sarf malzemesi";
            var level = Number(prefix + "9." + index); var max = Number(prefix + "8." + index);
            var unit = Number(prefix + "7." + index); var receptacle = Number(prefix + "4." + index) == 4;
            var percent = level >= 0 && unit == 19 && level <= 100 ? level
                : level >= 0 && max > 0 && level <= max ? (long?)Math.Round(level.Value * 100m / max.Value) : null;
            var value = percent.HasValue ? $"%{percent}" + (receptacle ? " boş alan" : " kalan")
                : level == -3 ? "Mevcut / yüzde bilinmiyor" : "Bilinmiyor";
            supplies.Add(new(name, value));
        }
        var trays = Indices("1.3.6.1.2.1.43.8.2.1.10").Select(index =>
        {
            var level = Number("1.3.6.1.2.1.43.8.2.1.10." + index);
            return new HealthItem(Text("1.3.6.1.2.1.43.8.2.1.18." + index) is { Length: > 0 } name ? name : "Tepsi " + index.Split('.').Last(),
                level == 0 ? "Boş" : level > 0 ? $"Bildirilen seviye: {level}" : level == -3 ? "Kâğıt var / adet bilinmiyor" : "Bilinmiyor");
        }).ToList();
        var counterIndex = Indices("1.3.6.1.2.1.43.10.2.1.4").FirstOrDefault();
        return new(status, Number("1.3.6.1.2.1.43.10.2.1.4." + counterIndex),
            Number("1.3.6.1.2.1.43.10.2.1.3." + counterIndex) switch { 7 => "baskı yüzü", 8 => "yaprak", _ => "cihaz birimi" }, supplies, trays, alerts);
    }
}

public sealed class SnmpHealthReader : IPrinterHealthReader
{
    public Task<HealthReading> ReadAsync(HealthProfile profile, CancellationToken ct) => Task.Run(() =>
    {
        if (!IPAddress.TryParse(profile.Address, out var address) || IPAddress.IsLoopback(address)) throw new InvalidOperationException("Geçersiz cihaz adresi.");
        var community = File.ReadAllText(profile.CommunityFile).Trim();
        if (community.Length is 0 or > 255) throw new InvalidOperationException("SNMP okuma bilgisi geçersiz.");
        var endpoint = new IPEndPoint(address, 161); var secret = new OctetString(community);
        // Prove the agent answers; no SET requests or device configuration changes are used.
        Messenger.Get(VersionCode.V2, endpoint, secret, [new Variable(new ObjectIdentifier("1.3.6.1.2.1.1.1.0"))], 2000);
        List<HealthValue> values = [];
        string[] roots = ["1.3.6.1.2.1.25.3.5.1", "1.3.6.1.2.1.43.11.1.1", "1.3.6.1.2.1.43.10.2.1.3", "1.3.6.1.2.1.43.10.2.1.4", "1.3.6.1.2.1.43.8.2.1.10", "1.3.6.1.2.1.43.8.2.1.18", "1.3.6.1.2.1.43.18.1.1"];
        foreach (var root in roots)
        {
            var previous = root;
            for (var i = 0; i < 64; i++)
            {
                ct.ThrowIfCancellationRequested();
                var request = new GetNextRequestMessage(Random.Shared.Next(1, int.MaxValue), VersionCode.V2, secret, [new Variable(new ObjectIdentifier(previous))]);
                var response = request.GetResponse(2000, endpoint).Pdu();
                if (response.ErrorStatus.ToInt32() != 0) throw new InvalidOperationException("SNMP okuma hatası.");
                var v = response.Variables.Single(); var oid = v.Id.ToString().TrimStart('.');
                if (!oid.StartsWith(root + ".", StringComparison.Ordinal) || v.Data is EndOfMibView or NoSuchInstance or NoSuchObject) break;
                if (oid == previous) throw new InvalidOperationException("SNMP tablo tekrarı.");
                values.Add(new(oid, v.Data switch { Integer32 x => x.ToInt32(), Counter32 x => x.ToUInt32(), _ => null },
                    v.Data is OctetString text ? text.ToString() : null,
                    v.Data is OctetString octets ? Convert.ToHexString(octets.GetRaw()) : null));
                previous = oid;
                if (i == 63) throw new InvalidOperationException("Cihaz tablosu sınırı aşıldı; sonuç eksik olabilir.");
            }
        }
        return HealthDecoder.Decode(values);
    }, ct);
}

public sealed class PrinterHealthMonitor(PrintDbContext db, IPrinterHealthReader reader, IConfiguration config)
{
    public static HealthProfile? Profile(IConfiguration config, int id) => config.GetSection("DeviceHealth:Profiles").Get<HealthProfile[]>()?.SingleOrDefault(p => p.PrinterId == id);
    public static bool Enabled(IConfiguration config) => config.GetValue("DeviceHealth:Enabled", false);
    public async Task<bool> CheckAsync(int id, CancellationToken ct)
    {
        var profile = Profile(config, id); if (!Enabled(config) || profile is null) return false;
        var printer = await db.Printers.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (printer is null) return false;
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT OR IGNORE INTO PrinterHealthSnapshots (Id) VALUES ({id})", ct);
        var now = DateTime.UtcNow;
        var claimed = await db.PrinterHealthSnapshots.Where(s => s.Id == id && (s.NextCheckUtc == null || s.NextCheckUtc <= now)
            && (s.LeaseUntilUtc == null || s.LeaseUntilUtc <= now)).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastAttemptUtc, now).SetProperty(x => x.LeaseUntilUtc, now.AddMinutes(2)), ct);
        if (claimed == 0) return false;
        try
        {
            if (printer.IpAddress != profile.Address) throw new InvalidOperationException("Envanter ve izleme adresleri eşleşmiyor.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var data = await reader.ReadAsync(profile, timeout.Token);
            var json = JsonSerializer.Serialize(data);
            await FinishAsync(id, now, profile.Address, json, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await FinishAsync(id, now, profile.Address, null,
                printer.IpAddress != profile.Address ? "Envanter IP adresi değişti; izleme yapılandırmasını güncelleyin."
                    : "Güncel veri alınamadı. Ağ erişimi ve SNMP okuma ayarlarını kontrol edin.");
        }
        return true;
    }
    private async Task FinishAsync(int id, DateTime now, string address, string? json, string? error)
    {
        if (error is null)
            await db.PrinterHealthSnapshots.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.DataJson, json)
                .SetProperty(x => x.LastSuccessUtc, DateTime.UtcNow).SetProperty(x => x.Address, address)
                .SetProperty(x => x.Error, (string?)null).SetProperty(x => x.NextCheckUtc, now.AddMinutes(1)).SetProperty(x => x.LeaseUntilUtc, (DateTime?)null));
        else
            await db.PrinterHealthSnapshots.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Error, error)
                .SetProperty(x => x.NextCheckUtc, now.AddMinutes(1)).SetProperty(x => x.LeaseUntilUtc, (DateTime?)null));
    }
}

public sealed class PrinterHealthWorker(IServiceScopeFactory scopes, IConfiguration config, IHostEnvironment env,
    ILogger<PrinterHealthWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (env.IsEnvironment("Testing") || !PrinterHealthMonitor.Enabled(config) || ServerDeployment.Collector(config)) return;
        while (!ct.IsCancellationRequested)
        {
            foreach (var profile in config.GetSection("DeviceHealth:Profiles").Get<HealthProfile[]>() ?? [])
            {
                try { using var scope = scopes.CreateScope(); await scope.ServiceProvider.GetRequiredService<PrinterHealthMonitor>().CheckAsync(profile.PrinterId, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex) { logger.LogWarning("Cihaz sağlığı kontrolü tamamlanamadı ({ErrorType}).", ex.GetType().Name); }
            }
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        }
    }
}
