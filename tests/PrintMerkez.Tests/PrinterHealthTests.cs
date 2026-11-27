using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrintMerkez.Core;
using PrintMerkez.Web.Data;
using PrintMerkez.Web.Services;

namespace PrintMerkez.Tests;
public sealed class PrinterHealthTests
{
    private sealed class Reader : IPrinterHealthReader
    {
        public int Calls; public bool Fail;
        public Task<HealthReading> ReadAsync(HealthProfile profile,CancellationToken ct)
        { Calls++;if(Fail)throw new IOException(); return Task.FromResult(new HealthReading("Hazır / beklemede",63253,"baskı yüzü",[new("Toner","Bilinmiyor")],[],[])); }
    }
    private static IConfiguration Config(string address="10.60.23.4")=>new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
    { ["DeviceHealth:Enabled"]="true",["DeviceHealth:Profiles:0:PrinterId"]="1",["DeviceHealth:Profiles:0:Address"]=address }).Build();
    private static HealthValue N(string oid,long n)=>new(oid,n);
    [Fact]
    public void UnknownTonerAndWasteContainerAreNeverZeroPercentAndDeviceCountsAreSeparate()
    {
        var data=HealthDecoder.Decode([
            N("1.3.6.1.2.1.25.3.5.1.1.1",3),N("1.3.6.1.2.1.43.11.1.1.5.1.1",3),
            N("1.3.6.1.2.1.43.11.1.1.8.1.1",-2),N("1.3.6.1.2.1.43.11.1.1.9.1.1",-2),
            N("1.3.6.1.2.1.43.11.1.1.5.1.2",4),N("1.3.6.1.2.1.43.11.1.1.9.1.2",-3),
            N("1.3.6.1.2.1.43.10.2.1.4.1.1",63253),N("1.3.6.1.2.1.43.10.2.1.3.1.1",7),
            N("1.3.6.1.2.1.43.8.2.1.10.1.1",0)]);
        Assert.Equal("Hazır / beklemede",data.Status);Assert.Equal(63253,data.Counter);Assert.Equal("baskı yüzü",data.CounterUnit);
        Assert.Equal("Bilinmiyor",data.Supplies[0].Value);Assert.DoesNotContain("%",data.Supplies[1].Value);Assert.Equal("Boş",data.Trays[0].Value);
    }
    [Fact]
    public void PercentAndCapacityAreInterpretedWithBoundsAndErrorBits()
    {
        var data=HealthDecoder.Decode([N("1.3.6.1.2.1.43.11.1.1.5.1.1",3),N("1.3.6.1.2.1.43.11.1.1.8.1.1",200),N("1.3.6.1.2.1.43.11.1.1.9.1.1",50),
            new HealthValue("1.3.6.1.2.1.25.3.5.1.1.1",3),new HealthValue("1.3.6.1.2.1.25.3.5.1.2.1",Hex:"04")]);
        Assert.Equal("%25 kalan",data.Supplies[0].Value);Assert.Contains(data.Alerts,a=>a.Name=="Kâğıt sıkışması");Assert.Equal("Cihaz uyarı bildiriyor",data.Status);
    }
    [Fact]
    public async Task PollingRetainsLastGoodDataOnFailureAndDoesNotPollBeforeDue()
    {
        using var app=new AppFactory();using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var printer=await db.Printers.FindAsync(1);printer!.IpAddress="10.60.23.4";await db.SaveChangesAsync();
        var jobs=await db.Jobs.CountAsync();var reader=new Reader();var monitor=new PrinterHealthMonitor(db,reader,Config());
        Assert.True(await monitor.CheckAsync(1,default));Assert.False(await monitor.CheckAsync(1,default));Assert.Equal(1,reader.Calls);
        var good=await db.PrinterHealthSnapshots.AsNoTracking().SingleAsync();
        await db.PrinterHealthSnapshots.ExecuteUpdateAsync(s=>s.SetProperty(x=>x.NextCheckUtc,DateTime.UtcNow.AddMinutes(-1)));
        reader.Fail=true;Assert.True(await monitor.CheckAsync(1,default));
        var bad=await db.PrinterHealthSnapshots.AsNoTracking().SingleAsync();Assert.Equal(good.DataJson,bad.DataJson);Assert.Equal(good.LastSuccessUtc,bad.LastSuccessUtc);Assert.NotNull(bad.Error);Assert.Null(bad.LeaseUntilUtc);
        Assert.Equal(jobs,await db.Jobs.CountAsync());
    }
    [Fact]
    public async Task ChangedAddressNeverContactsWrongDeviceAndLeasePreventsDuplicateWork()
    {
        using var app=new AppFactory();using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var reader=new Reader();var monitor=new PrinterHealthMonitor(db,reader,Config());
        await monitor.CheckAsync(1,default);Assert.Equal(0,reader.Calls);Assert.NotNull((await db.PrinterHealthSnapshots.SingleAsync()).Error);
        await db.PrinterHealthSnapshots.ExecuteUpdateAsync(s=>s.SetProperty(x=>x.NextCheckUtc,DateTime.UtcNow.AddMinutes(-1)).SetProperty(x=>x.LeaseUntilUtc,DateTime.UtcNow.AddMinutes(1)));
        Assert.False(await monitor.CheckAsync(1,default));Assert.Equal(0,reader.Calls);
        Assert.False(await monitor.CheckAsync(999,default));
    }
    [Fact]
    public async Task HealthPageInventoryLinkUnknownPrinterAndAntiforgeryWork()
    {
        using var app=new AppFactory();using var client=app.CreateClient();
        Assert.Contains("/Printers/Health/1",await client.GetStringAsync("/Printers"));
        var page=WebUtility.HtmlDecode(await client.GetStringAsync("/Printers/Health/1"));Assert.Contains("yapılandırılmamış",page);
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync("/Printers/Health/99999")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await client.PostAsync("/Printers/Health/1",new FormUrlEncodedContent(new Dictionary<string,string>()))).StatusCode);
        var live=await client.GetStringAsync("/Printers/Health/1?handler=Live");Assert.DoesNotContain("<!DOCTYPE",live);
    }
}
