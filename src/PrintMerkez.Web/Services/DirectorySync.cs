using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrintMerkez.Core;
using PrintMerkez.Web.Data;

namespace PrintMerkez.Web.Services;

public sealed class DirectorySync(PrintDbContext db, IAdDirectoryReader reader, IConfiguration config,
    ILogger<DirectorySync> logger)
{
    public static bool Enabled(IConfiguration config) => config.GetValue("DirectorySync:Enabled", false)
        && !(ServerDeployment.Enabled(config) && ServerDeployment.Collector(config));
    public static int IntervalMinutes(IConfiguration config) => Math.Clamp(config.GetValue("DirectorySync:IntervalMinutes", 60), 5, 1440);
    public async Task EnsureStateAsync(CancellationToken ct = default) =>
        await db.Database.ExecuteSqlRawAsync("INSERT OR IGNORE INTO DirectorySyncStates (Id) VALUES (1)", ct);

    public async Task<bool> RequestAsync(string actor, CancellationToken ct = default)
    {
        if (!Enabled(config)) return false;
        await EnsureStateAsync(ct);
        var now = DateTime.UtcNow;
        var requested = await db.DirectorySyncStates.Where(s => s.Id == 1 && (s.LeaseUntilUtc == null || s.LeaseUntilUtc <= now))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextAttemptUtc, now), ct);
        if (requested == 0) return false;
        await AuditAsync(actor, "AD senkronizasyonu istendi", null, ct);
        return true;
    }

    // Database lease prevents overlapping manual/automatic runs and multiple web processes.
    public async Task<bool> TickAsync(CancellationToken ct)
    {
        if (!Enabled(config)) return false;
        await EnsureStateAsync(ct);
        var now = DateTime.UtcNow;
        var token = Guid.NewGuid().ToString("N");
        var claimed = await db.DirectorySyncStates.Where(s => s.Id == 1
                && (s.NextAttemptUtc == null || s.NextAttemptUtc <= now)
                && (s.LeaseUntilUtc == null || s.LeaseUntilUtc <= now))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseToken, token).SetProperty(x => x.LeaseUntilUtc, now.AddMinutes(5))
                .SetProperty(x => x.LastAttemptUtc, now), ct);
        if (claimed == 0) return false;
        DirectoryImportReport report;
        try
        {
            await AuditAsync("AD senkronizasyon servisi", "AD senkronizasyonu başladı", null, ct);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            var snapshot = await reader.ReadAsync(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            if (snapshot.ExportedUtc < now.AddMinutes(-5) || snapshot.ExportedUtc > DateTime.UtcNow.AddSeconds(30))
                throw new InvalidOperationException("AD anlık görüntüsü güncel değil.");
            if (!await db.DirectorySyncStates.AnyAsync(s => s.Id == 1 && s.LeaseToken == token && s.LeaseUntilUtc > DateTime.UtcNow, deadline.Token))
                throw new InvalidOperationException("Senkronizasyon çalışma kilidi geçerli değil.");
            report = await new DirectoryImport(db).RunAsync(snapshot, false, deadline.Token, synchronize: true);
        }
        catch (Exception ex)
        {
            // Never save tracked user changes after a failed import transaction.
            db.ChangeTracker.Clear();
            logger.LogWarning(ex, "AD senkronizasyonu tamamlanamadı.");
            var error = ex is OperationCanceledException or TimeoutException
                ? "Senkronizasyon durduruldu veya süre aşıldı. Son başarılı kayıtlar korunuyor."
                : "AD okunamadı veya aktarım doğrulanamadı. Son başarılı kayıtlar korunuyor. Bağlantı ve servis hesabı izinlerini kontrol edin.";
            await db.DirectorySyncStates.Where(s => s.Id == 1 && s.LeaseToken == token)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastError, error).SetProperty(x => x.NextAttemptUtc, DateTime.UtcNow.AddMinutes(5))
                    .SetProperty(x => x.LeaseUntilUtc, (DateTime?)null).SetProperty(x => x.LeaseToken, (string?)null), CancellationToken.None);
            await AuditAsync("AD senkronizasyon servisi", "AD senkronizasyonu tamamlanamadı", JsonSerializer.Serialize(new { Error = error }), CancellationToken.None);
            return true;
        }
        // The user transaction has committed. A status-write failure must not claim that it was rolled back.
        var completed = DateTime.UtcNow;
        var json = JsonSerializer.Serialize(report);
        await db.DirectorySyncStates.Where(s => s.Id == 1 && s.LeaseToken == token)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSuccessUtc, completed)
                .SetProperty(x => x.LastReportJson, json).SetProperty(x => x.LastError, (string?)null)
                .SetProperty(x => x.NextAttemptUtc, completed.AddMinutes(IntervalMinutes(config)))
                .SetProperty(x => x.LeaseUntilUtc, (DateTime?)null).SetProperty(x => x.LeaseToken, (string?)null), CancellationToken.None);
        await AuditAsync("AD senkronizasyon servisi", "AD senkronizasyonu tamamlandı", json, CancellationToken.None);
        return true;
    }

    private async Task AuditAsync(string actor, string action, string? json, CancellationToken ct)
    {
        db.AuditEntries.Add(new AuditEntry { OccurredAtUtc = DateTime.UtcNow, Actor = actor,
            Entity = "DirectorySync", EntityKey = "trnavm.com", Action = action, AfterJson = json });
        await db.SaveChangesAsync(ct);
    }
}

public sealed class DirectorySyncWorker(IServiceScopeFactory scopes, IConfiguration config,
    IHostEnvironment environment, ILogger<DirectorySyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (environment.IsEnvironment("Testing") || !DirectorySync.Enabled(config)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<DirectorySync>().TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "AD senkronizasyon durumu işlenemedi; yeniden denenecek."); }
            try { await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
