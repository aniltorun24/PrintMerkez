using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PrintMerkez.Core;
using PrintMerkez.Web.Data;
using PrintMerkez.Web.Services;

namespace PrintMerkez.Web.Pages.Printers;
public sealed class HealthModel(PrintDbContext db, IConfiguration config) : PageModel
{
    public Printer Printer { get; private set; } = null!;
    public PrinterHealthSnapshot? Snapshot { get; private set; }
    public HealthReading? Reading { get; private set; }
    public bool Configured { get; private set; }
    public bool Fresh => Snapshot?.LastSuccessUtc > DateTime.UtcNow.AddMinutes(-2) && Snapshot.Error is null && Snapshot.Address == Printer.IpAddress && Configured;
    public async Task<IActionResult> OnGetAsync(int id)
    {
        var printer = await db.Printers.AsNoTracking().Include(p => p.Location).SingleOrDefaultAsync(p => p.Id == id);
        if (printer is null) return NotFound(); Printer = printer;
        var profile = PrinterHealthMonitor.Profile(config, id);
        Configured = PrinterHealthMonitor.Enabled(config) && profile is not null && profile.Address == printer.IpAddress;
        Snapshot = await db.PrinterHealthSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id);
        if (Snapshot?.DataJson is not null && Snapshot.Address == printer.IpAddress) Reading = JsonSerializer.Deserialize<HealthReading>(Snapshot.DataJson);
        Response.Headers.CacheControl="no-store";
        return Page();
    }
    public async Task<IActionResult> OnGetLiveAsync(int id)
    {
        var result = await OnGetAsync(id);
        if (result is NotFoundResult) return result;
        return Partial("_PrinterHealth", this);
    }
    public async Task<IActionResult> OnPostAsync(int id)
    {
        var result = await OnGetAsync(id);
        if (result is NotFoundResult) return result;
        if (!Configured) return BadRequest("Bu yazıcı için izleme yapılandırılmamış.");
        await db.PrinterHealthSnapshots.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.NextCheckUtc, DateTime.UtcNow));
        TempData["Success"]="Kontrol istendi; sonuç kısa süre içinde güncellenecek.";
        return RedirectToPage(new { id });
    }
    public static string Local(DateTime? time) => time.HasValue ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(time.Value,DateTimeKind.Utc),
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).ToString("dd.MM.yyyy HH:mm:ss") : "Henüz yok";
}
