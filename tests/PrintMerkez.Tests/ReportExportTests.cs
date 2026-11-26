using System.Net;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrintMerkez.Core;
using PrintMerkez.Web.Data;
using PrintMerkez.Web.Services;

namespace PrintMerkez.Tests;

public sealed class ReportExportTests
{
    private const string Period = "From=2024-02-01&To=2024-02-01";

    private static async Task Seed(AppFactory app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var second = new Printer { Name = "Rapor yazıcısı", Model = "Test", LocationId = 2 };
        db.Printers.Add(second); await db.SaveChangesAsync();
        PrintJob Job(string account, DateTime time, int? impressions = 3, long? cost = 125,
            PrintJobStatus status = PrintJobStatus.QueueCompleted, string? department = "Muhasebe",
            EventSource source = EventSource.WindowsPrintService, int location = 1, int printer = 1) => new()
        {
            EventId = Guid.NewGuid().ToString("N"), Server = "REPORT-TEST", Account = account,
            PrinterId = printer, LocationId = location, OccurredAtUtc = DateTime.SpecifyKind(time, DateTimeKind.Utc),
            Impressions = impressions, Copies = 3, Color = PrintColor.Monochrome,
            CostKurus = cost, CostState = status != PrintJobStatus.QueueCompleted ? CostState.NotChargeable
                : cost.HasValue ? CostState.Calculated : CostState.MissingMetadata,
            Source = source, Status = status, DepartmentName = department
        };
        // Istanbul day starts at 21:00 UTC on the previous day.
        var start = new DateTime(2024, 1, 31, 21, 0, 0);
        db.Jobs.AddRange(
            Job("report-lower-bound", start),
            Job("report-last-second", start.AddDays(1).AddSeconds(-1), 6, 250),
            Job("report-unknown", start.AddHours(2), null, null, department: null),
            Job("report-cancelled", start.AddHours(3), 999, null, PrintJobStatus.Cancelled),
            Job("report-other-location", start.AddHours(4), 2, 0, department: "İK", location: 2, printer: second.Id),
            Job("report-before", start.AddSeconds(-1), 1000, 100000),
            Job("report-after", start.AddDays(1), 1000, 100000),
            Job("report-simulation", start.AddHours(1), 500, 50000, source: EventSource.Simulation));
        await db.SaveChangesAsync();
    }

    private static List<string[]> ReadSheet(SpreadsheetDocument document, string name)
    {
        var sheet = document.WorkbookPart!.Workbook!.Sheets!.Elements<Sheet>().Single(s => s.Name == name);
        var part = (WorksheetPart)document.WorkbookPart!.GetPartById(sheet.Id!);
        return part.Worksheet!.Descendants<Row>().Select(r => r.Elements<Cell>().Select(c => c.InnerText).ToArray()).ToList();
    }

    [Fact]
    public async Task SummariesRespectTurkeyDaySourceLocationUnknownsAndCopies()
    {
        using var app = new AppFactory(); using var client = app.CreateClient(); await Seed(app);
        var response = await client.GetAsync($"/Reports?handler=Export&format=xlsx&{Period}&LocationId=1");
        response.EnsureSuccessStatusCode();
        using var document = SpreadsheetDocument.Open(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), false);
        Assert.Empty(new OpenXmlValidator().Validate(document));
        var departments = ReadSheet(document, "Departmanlar");
        Assert.Equal(3, departments.Count);
        var accounting = departments.Single(r => r[1] == "Muhasebe");
        Assert.Equal("3", accounting[3]); // Includes cancelled in job count only.
        Assert.Equal("9", accounting[4]); // 3 + 6; copies are not multiplied again.
        Assert.Equal("3.75", accounting[6]);
        Assert.Equal("2", accounting[7]);
        var missing = departments.Single(r => r[1] == "Departman eşleşmedi");
        Assert.Equal("1", missing[5]); Assert.Equal("", missing[6]); Assert.Equal("1", missing[8]);
        var printer = ReadSheet(document, "Yazıcılar")[1];
        Assert.Equal("4", printer[3]); Assert.Equal("9", printer[4]); Assert.Equal("1", printer[5]);
        Assert.Equal("3.75", printer[6]);
        var html = WebUtility.HtmlDecode(await client.GetStringAsync($"/Reports?{Period}&LocationId=1"));
        Assert.Contains("Departman bazında özet", html); Assert.Contains("3,75", html);
        Assert.DoesNotContain("report-simulation", html);
    }

    [Fact]
    public async Task BothSummaryFormatsContainSameScopeAndTotalsIncludingFreeJobs()
    {
        using var app = new AppFactory(); using var client = app.CreateClient(); await Seed(app);
        var csv = await client.GetStringAsync($"/Reports?handler=Export&format=csv&{Period}");
        Assert.Contains("\"2024-02-01\"", csv); Assert.Contains("\"3,75\"", csv);
        Assert.Contains("\"Departman\";\"İK\"", csv); Assert.Contains("\"Yazıcı\";\"Rapor yazıcısı\"", csv);
        var bytes = await client.GetByteArrayAsync($"/Reports?handler=Export&format=xlsx&{Period}");
        using var document = SpreadsheetDocument.Open(new MemoryStream(bytes), false);
        var free = ReadSheet(document, "Departmanlar").Single(r => r[1] == "İK");
        Assert.Equal("0", free[6]); Assert.Equal("1", free[7]);
        Assert.Equal(3, document.WorkbookPart!.Workbook!.Sheets!.Count());
    }

    [Fact]
    public async Task HistoryExportPreservesFiltersAndWritesNumericCellsWithoutFormulas()
    {
        using var app = new AppFactory(); using var client = app.CreateClient(); await Seed(app);
        var response = await client.GetAsync($"/Jobs?handler=Export&format=xlsx&{Period}&Search=report-lower-bound");
        Assert.Equal(TabularExport.XlsxContentType, response.Content.Headers.ContentType!.MediaType);
        Assert.EndsWith(".xlsx", response.Content.Headers.ContentDisposition!.FileNameStar);
        using var document = SpreadsheetDocument.Open(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), false);
        Assert.Empty(new OpenXmlValidator().Validate(document));
        var rows = ReadSheet(document, "Baskı geçmişi"); Assert.Equal(2, rows.Count);
        Assert.Equal("report-lower-bound", rows[1][0]); Assert.Equal("3", rows[1][4]); Assert.Equal("1.25", rows[1][12]);
        var csv = await client.GetStringAsync($"/Jobs?handler=Export&format=csv&{Period}&Search=report-lower-bound");
        Assert.Contains("\"1,25\"", csv); Assert.DoesNotContain("report-after", csv);
    }

    [Fact]
    public void SpreadsheetTextIsLiteralAndCsvProtectsFormulaInjection()
    {
        var table = new ExportTable("Test", ["Metin", "Tutar"], [new object?[] { "=HYPERLINK(\"https://example.com\")", 12.34m }], [1]);
        using var document = SpreadsheetDocument.Open(new MemoryStream(TabularExport.Xlsx(table)), false);
        Assert.Empty(new OpenXmlValidator().Validate(document));
        var cells = document.WorkbookPart!.WorksheetParts.Single().Worksheet!.Descendants<Row>().Last().Elements<Cell>().ToArray();
        Assert.Equal(CellValues.InlineString, cells[0].DataType!.Value); Assert.Null(cells[0].CellFormula);
        Assert.Equal(CellValues.Number, cells[1].DataType!.Value); Assert.Equal("12.34", cells[1].InnerText);
        Assert.Contains("'=HYPERLINK", System.Text.Encoding.UTF8.GetString(TabularExport.Csv(table)));
    }

    [Theory]
    [InlineData("/Reports?From=2024-02-02&To=2024-02-01")]
    [InlineData("/Reports?From=bad&To=2024-02-01")]
    [InlineData("/Reports?From=2023-01-01&To=2024-02-01")]
    [InlineData("/Reports?LocationId=99999")]
    [InlineData("/Reports?Source=999")]
    public async Task InvalidReportFiltersCannotExport(string path)
    {
        using var app = new AppFactory(); using var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path + "&handler=Export&format=xlsx")).StatusCode);
        var page = await client.GetStringAsync(path); Assert.Contains("validation-summary-errors", page);
    }

    [Theory]
    [InlineData("/Jobs?handler=Export&format=pdf")]
    [InlineData("/Reports?handler=Export&format=pdf")]
    public async Task UnknownFormatsAreRejected(string path)
    {
        using var app = new AppFactory(); using var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task ReportLiveUpdatesRetainFiltersAndRevalidate()
    {
        using var app = new AppFactory(); using var client = app.CreateClient(); await Seed(app);
        var path = $"/Reports?handler=Live&{Period}&LocationId=1";
        var first = await client.GetAsync(path); first.EnsureSuccessStatusCode();
        var html = WebUtility.HtmlDecode(await first.Content.ReadAsStringAsync());
        Assert.Contains("3,75", html); Assert.DoesNotContain("<!DOCTYPE", html);
        using var unchanged = new HttpRequestMessage(HttpMethod.Get, path);
        unchanged.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await client.SendAsync(unchanged)).StatusCode);
        app.Services.GetRequiredService<LiveUpdates>().Publish();
        using var changed = new HttpRequestMessage(HttpMethod.Get, path);
        changed.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(changed)).StatusCode);
    }

    [Fact]
    public async Task ExplicitSimulationAndCombinedSourcesAreNotConfusedWithDefaultWindows()
    {
        using var app = new AppFactory(); using var client = app.CreateClient(); await Seed(app);
        using var simulation = SpreadsheetDocument.Open(new MemoryStream(await client.GetByteArrayAsync(
            $"/Reports?handler=Export&format=xlsx&{Period}&Source=Simulation")), false);
        Assert.Equal("500", ReadSheet(simulation, "Departmanlar")[1][4]);
        using var all = SpreadsheetDocument.Open(new MemoryStream(await client.GetByteArrayAsync(
            $"/Reports?handler=Export&format=xlsx&{Period}&Source=")), false);
        Assert.Equal("509", ReadSheet(all, "Departmanlar").Single(r => r[1] == "Muhasebe")[4]);
        Assert.Contains(ReadSheet(all, "Rapor bilgisi"), r => r[1] == "Tümü (simülasyon dahil)");
    }

    [Fact]
    public async Task EmptyReportStillProducesValidWorkbookAndDropdownsRender()
    {
        using var app = new AppFactory(); using var client = app.CreateClient();
        var bytes = await client.GetByteArrayAsync($"/Reports?handler=Export&format=xlsx&{Period}");
        using var document = SpreadsheetDocument.Open(new MemoryStream(bytes), false);
        Assert.Empty(new OpenXmlValidator().Validate(document)); Assert.Single(ReadSheet(document, "Departmanlar"));
        foreach (var path in new[] { "/Jobs", "/Reports" })
        {
            var html = await client.GetStringAsync(path);
            Assert.Contains("name=\"format\"", html); Assert.Contains("value=\"csv\"", html); Assert.Contains("value=\"xlsx\"", html);
        }
    }
}
