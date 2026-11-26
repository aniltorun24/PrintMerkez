using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PrintMerkez.Core;
using PrintMerkez.Web.Data;
using PrintMerkez.Web.Services;

namespace PrintMerkez.Web.Pages.Reports;

public sealed class IndexModel(PrintDbContext db) : PageModel
{
    private static DateTime Today => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).Date;
    [BindProperty(SupportsGet = true)] public DateTime From { get; set; } = new(Today.Year, Today.Month, 1);
    [BindProperty(SupportsGet = true)] public DateTime To { get; set; } = Today;
    [BindProperty(SupportsGet = true)] public int? LocationId { get; set; }
    [BindProperty(SupportsGet = true)] public EventSource? Source { get; set; } = EventSource.WindowsPrintService;
    public List<Location> Locations { get; private set; } = [];
    public List<SummaryRow> Departments { get; private set; } = [];
    public List<SummaryRow> Printers { get; private set; } = [];
    public long Jobs => Departments.Sum(r => r.Jobs);
    public long Impressions => Departments.Sum(r => r.Impressions);
    public long UnknownCounts => Departments.Sum(r => r.UnknownCounts);
    public long MissingCosts => Departments.Sum(r => r.MissingCosts);
    public long PricedJobs => Departments.Sum(r => r.PricedJobs);
    public long? CostKurus => PricedJobs == 0 ? null : Departments.Sum(r => r.CostKurus ?? 0);

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnGetLiveAsync([FromServices] LiveUpdates live)
    {
        var unchanged = LiveUpdates.NotModified(this, live);
        if (unchanged is not null) return unchanged;
        if (!await LoadAsync()) return BadRequest("Rapor filtreleri geçersiz.");
        return Partial("_ReportLive", this);
    }

    private async Task<bool> LoadAsync()
    {
        Locations = await db.Locations.AsNoTracking().OrderBy(l => l.Name).ToListAsync();
        if (From.Year is < 2000 or > 2100 || To.Year is < 2000 or > 2100 || From.Date > To.Date)
            ModelState.AddModelError("", "2000–2100 aralığında geçerli bir başlangıç ve bitiş tarihi seçin.");
        else if ((To.Date - From.Date).TotalDays > 365)
            ModelState.AddModelError("", "Tek raporda en fazla 366 günlük tarih aralığı seçebilirsiniz.");
        if (Source.HasValue && !Enum.IsDefined(Source.Value)) ModelState.AddModelError("", "Geçersiz kayıt kaynağı.");
        if (LocationId.HasValue && !Locations.Any(l => l.Id == LocationId)) ModelState.AddModelError("", "Geçersiz lokasyon.");
        if (!ModelState.IsValid) return false;
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
        var start = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(From.Date, DateTimeKind.Unspecified), zone);
        var end = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(To.Date.AddDays(1), DateTimeKind.Unspecified), zone);
        var query = db.Jobs.AsNoTracking().Where(j => j.OccurredAtUtc >= start && j.OccurredAtUtc < end);
        if (Source.HasValue) query = query.Where(j => j.Source == Source);
        if (LocationId.HasValue) query = query.Where(j => j.LocationId == LocationId);
        // Both summaries use the same database snapshot, even while the collector is writing.
        await using var transaction = await db.Database.BeginTransactionAsync();
        Departments = await Aggregate(query.GroupBy(j => j.DepartmentName ?? "Departman eşleşmedi"));
        Printers = await query.GroupBy(j => new { j.PrinterId, j.Printer.Name })
            .Select(g => new SummaryRow
            {
                Name = g.Key.Name, PrinterId = g.Key.PrinterId, Jobs = g.LongCount(),
                Impressions = g.Sum(j => j.Status == PrintJobStatus.QueueCompleted ? (long?)j.Impressions : 0) ?? 0,
                UnknownCounts = g.LongCount(j => j.Status == PrintJobStatus.QueueCompleted && j.Impressions == null),
                MissingCosts = g.LongCount(j => j.Status == PrintJobStatus.QueueCompleted && j.CostState != CostState.Calculated),
                PricedJobs = g.LongCount(j => j.CostState == CostState.Calculated),
                CostKurus = g.Count(j => j.CostState == CostState.Calculated) == 0 ? null
                    : g.Sum(j => j.CostState == CostState.Calculated ? j.CostKurus : null)
            }).OrderByDescending(r => r.Impressions).ThenBy(r => r.Name).ThenBy(r => r.PrinterId).ToListAsync();
        await transaction.CommitAsync();
        return true;
    }

    private static Task<List<SummaryRow>> Aggregate(IQueryable<IGrouping<string, PrintJob>> groups) => groups
        .Select(g => new SummaryRow
        {
            Name = g.Key, Jobs = g.LongCount(),
            Impressions = g.Sum(j => j.Status == PrintJobStatus.QueueCompleted ? (long?)j.Impressions : 0) ?? 0,
            UnknownCounts = g.LongCount(j => j.Status == PrintJobStatus.QueueCompleted && j.Impressions == null),
            MissingCosts = g.LongCount(j => j.Status == PrintJobStatus.QueueCompleted && j.CostState != CostState.Calculated),
            PricedJobs = g.LongCount(j => j.CostState == CostState.Calculated),
            CostKurus = g.Count(j => j.CostState == CostState.Calculated) == 0 ? null
                : g.Sum(j => j.CostState == CostState.Calculated ? j.CostKurus : null)
        }).OrderByDescending(r => r.Impressions).ThenBy(r => r.Name).ToListAsync();

    public async Task<IActionResult> OnGetExportAsync(string format = "csv")
    {
        format = format.ToLowerInvariant();
        if (format is not ("csv" or "xlsx")) return BadRequest("Geçersiz dosya türü.");
        if (!await LoadAsync()) return BadRequest("Rapor filtreleri geçersiz.");
        if (Departments.Count + Printers.Count > 5000) return BadRequest("Dışa aktarım için filtreleri daraltın. Sınır 5.000 özet satırı.");
        string[] headers = ["Gruplama", "Grup", "Yazıcı kimliği", "İş sayısı", "Doğrulanmış baskı yüzü", "Adedi doğrulanmamış iş", "Hesaplanan tutar (TL)", "Maliyeti hesaplanan iş", "Maliyeti eksik iş"];
        IEnumerable<object?[]> Rows(IEnumerable<SummaryRow> rows, string group) => rows.Select(r => new object?[]
        {
            group, r.Name, r.PrinterId, r.Jobs, r.Impressions, r.UnknownCounts,
            r.CostKurus.HasValue ? r.CostKurus.Value / 100m : null, r.PricedJobs, r.MissingCosts
        });
        var departments = new ExportTable("Departmanlar", headers, Rows(Departments, "Departman"), [6]);
        var printers = new ExportTable("Yazıcılar", headers, Rows(Printers, "Yazıcı"), [6]);
        var scope = new ExportTable("Rapor bilgisi", ["Alan", "Değer"], new object?[][]
        {
            ["Başlangıç (Türkiye)", From.ToString("yyyy-MM-dd")], ["Bitiş (Türkiye, dahil)", To.ToString("yyyy-MM-dd")],
            ["Lokasyon", Locations.FirstOrDefault(l => l.Id == LocationId)?.Name ?? "Tümü"],
            ["Kaynak", Source is null ? "Tümü (simülasyon dahil)" : Source == EventSource.WindowsPrintService ? "Windows" : "Simülasyon"],
            ["Kapsam", "Baskı yüzü yalnızca kuyruğu tamamlanan işlerin bilinen toplamıdır; eksik adet/maliyet sıfır sayılmaz. Departman iş anındaki kayıttır."],
            ["Oluşturulma (Türkiye)", TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).ToString("yyyy-MM-dd HH:mm:ss")]
        });
        var name = $"baski-maliyet-ozeti-{From:yyyyMMdd}-{To:yyyyMMdd}";
        return format == "xlsx"
            ? File(TabularExport.Xlsx(scope, departments, printers), TabularExport.XlsxContentType, name + ".xlsx")
            : File(TabularExport.Csv(new ExportTable("Özet", ["Başlangıç (Türkiye)", "Bitiş (Türkiye)", "Lokasyon filtresi", "Kaynak filtresi", .. headers],
                departments.Rows.Concat(printers.Rows).Select(row => new object?[] { From.ToString("yyyy-MM-dd"), To.ToString("yyyy-MM-dd"),
                    Locations.FirstOrDefault(l => l.Id == LocationId)?.Name ?? "Tümü", Source?.ToString() ?? "Tümü (simülasyon dahil)" }.Concat(row).ToArray()))),
                "text/csv; charset=utf-8", name + ".csv");
    }

    public sealed class SummaryRow
    {
        public string Name { get; set; } = "";
        public int? PrinterId { get; set; }
        public long Jobs { get; set; }
        public long Impressions { get; set; }
        public long UnknownCounts { get; set; }
        public long? CostKurus { get; set; }
        public long PricedJobs { get; set; }
        public long MissingCosts { get; set; }
    }
}
