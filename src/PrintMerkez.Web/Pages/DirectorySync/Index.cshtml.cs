using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PrintMerkez.Core;
using PrintMerkez.Web.Data;
using PrintMerkez.Web.Services;

namespace PrintMerkez.Web.Pages.DirectorySync;

public sealed class IndexModel(PrintDbContext db, IConfiguration config, Services.DirectorySync sync) : PageModel
{
    public bool Enabled => Services.DirectorySync.Enabled(config);
    public int IntervalMinutes => Services.DirectorySync.IntervalMinutes(config);
    public DirectorySyncState? State { get; private set; }
    public DirectoryImportReport? Report { get; private set; }
    public bool Running => State?.LeaseUntilUtc > DateTime.UtcNow;
    public async Task OnGetAsync()
    {
        State = await db.DirectorySyncStates.AsNoTracking().SingleOrDefaultAsync(s => s.Id == 1);
        if (State?.LastReportJson is not null) Report = JsonSerializer.Deserialize<DirectoryImportReport>(State.LastReportJson);
    }
    public async Task<IActionResult> OnGetLiveAsync([FromServices] LiveUpdates live)
    {
        var unchanged = LiveUpdates.NotModified(this, live);
        if (unchanged is not null) return unchanged;
        await OnGetAsync();
        return Partial("_DirectorySyncStatus", this);
    }
    public async Task<IActionResult> OnPostAsync()
    {
        if (!Enabled) return BadRequest("Bu ortamda otomatik AD senkronizasyonu etkin değil.");
        var requested = await sync.RequestAsync(User.Identity?.Name ?? "Yönetici", HttpContext.RequestAborted);
        TempData["Success"] = requested ? "AD senkronizasyonu istendi. Arka plan servisi kısa süre içinde başlatacak."
            : "AD senkronizasyonu zaten devam ediyor.";
        return RedirectToPage();
    }
    public static string Local(DateTime? utc) => utc.HasValue
        ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).ToString("dd.MM.yyyy HH:mm:ss") : "Henüz yok";
}
