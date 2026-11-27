using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PrintMerkez.Core;
using PrintMerkez.Web.Data;
using PrintMerkez.Web.Services;

namespace PrintMerkez.Tests;

public sealed class DirectorySyncTests
{
    private sealed class Reader(Func<CancellationToken, Task<DirectoryExport>> read) : IAdDirectoryReader
    {
        public int Calls { get; private set; }
        public Task<DirectoryExport> ReadAsync(CancellationToken ct) { Calls++; return read(ct); }
    }
    private static DirectoryExportUser Row(string sam="sync-user", string department="Muhasebe", string office="MOI") => new()
    {
        ObjectGuid=Guid.NewGuid().ToString("D"),SamAccountName=sam,Name="AD name",DisplayName="AD name",
        Department=department,Office=office,Email="ad@example.invalid",Enabled=true,
        DistinguishedName=$"CN={sam},OU=Users,DC=trnavm,DC=com",Sid="S-1-5-21-1-2-3-1200"
    };
    private static DirectoryExport Export(params DirectoryExportUser[] rows) => new()
    {
        DomainDns="trnavm.com",DomainNetBios="TRNAVM",BaseDn="DC=trnavm,DC=com",
        ExportedBy="TEST",ExportedUtc=DateTime.UtcNow,Users=rows.ToList()
    };
    private static IConfiguration Config(bool enabled=true) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        { ["DirectorySync:Enabled"]=enabled.ToString(), ["DirectorySync:IntervalMinutes"]="60" }).Build();
    private static DirectorySync Sync(PrintDbContext db, IAdDirectoryReader reader, IConfiguration? config=null)
        => new(db,reader,config??Config(),NullLogger<DirectorySync>.Instance);
    private static async Task<Dictionary<string,string>> Form(HttpClient client,string path,Dictionary<string,string>? fields=null)
    {
        var html=await client.GetStringAsync(path); fields??=new();
        fields["__RequestVerificationToken"]=WebUtility.HtmlDecode(Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        fields["ChangeToken"]=WebUtility.HtmlDecode(Regex.Match(html,"name=\"ChangeToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        return fields;
    }

    [Fact]
    public async Task AutomaticImportUpdatesAdFieldsButKeepsIdentityHistoryAndNotificationRoles()
    {
        using var app=new AppFactory(); using var scope=app.Services.CreateScope(); var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var row=Row(); var importer=new DirectoryImport(db);
        var initial=await importer.RunAsync(Export(row),false,synchronize:true);
        Assert.Equal(1,initial.Added); var user=await db.DirectoryUsers.Include(u=>u.Department).Include(u=>u.Location).SingleAsync();
        var id=user.Id;user.Role=OrganizationRole.Manager;await db.SaveChangesAsync();
        var history=await db.Jobs.Select(j=>new{j.Id,j.Account,j.DepartmentName,j.CostKurus}).ToArrayAsync();
        row.SamAccountName="renamed-user";row.DisplayName="Renamed person";row.Email="new@example.invalid";
        row.Department="Teknik";row.Office="Korupark";row.Enabled=false;
        var changed=await importer.RunAsync(Export(row),false,synchronize:true);
        Assert.Equal(1,changed.Updated); Assert.Equal(0,changed.Added);
        Assert.Equal(id,user.Id);Assert.Equal("Renamed person",user.DisplayName);Assert.Equal("new@example.invalid",user.Email);
        Assert.Equal("Teknik",user.Department!.Name);Assert.Equal("Korupark AVM",user.Location!.Name);
        Assert.False(user.IsActive);Assert.Equal(OrganizationRole.Manager,user.Role);
        Assert.Equal(id,(await DirectoryAccounts.FindAsync("TRNAVM\\renamed-user",db))!.Id);
        Assert.Equal(history,await db.Jobs.Select(j=>new{j.Id,j.Account,j.DepartmentName,j.CostKurus}).ToArrayAsync());
    }

    [Fact]
    public async Task NoOpSyncDoesNotChangeUserTimestampsOrCreatePerUserAuditNoise()
    {
        using var app=new AppFactory();using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var row=Row();var importer=new DirectoryImport(db);await importer.RunAsync(Export(row),false,synchronize:true);
        var user=await db.DirectoryUsers.SingleAsync();var time=user.AdImportedAtUtc;
        var before=await db.AuditEntries.CountAsync(a=>a.Entity==nameof(DirectoryUser));
        var again=await importer.RunAsync(Export(row),false,synchronize:true);
        Assert.Equal(1,again.Unchanged);Assert.Equal(0,again.Updated);Assert.Equal(time,user.AdImportedAtUtc);
        Assert.Equal(before,await db.AuditEntries.CountAsync(a=>a.Entity==nameof(DirectoryUser)));
    }

    [Fact]
    public async Task UserEditAutomaticallyProtectsManualFieldsAndResetRestoresAdOwnership()
    {
        using var app=new AppFactory();using var client=app.CreateClient();using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var row=Row();var importer=new DirectoryImport(db);await importer.RunAsync(Export(row),false,synchronize:true);
        var user=await db.DirectoryUsers.SingleAsync();var path=$"/Users/Edit/{user.Id}";
        var fields=await Form(client,path,new(){["Input.Account"]=user.Account,["Input.DisplayName"]="Manual name",
            ["Input.Email"]="manual@example.invalid",["Input.DepartmentId"]="",["Input.LocationId"]="1",["Input.Role"]="Employee",["Input.IsActive"]="true"});
        (await client.PostAsync(path,new FormUrlEncodedContent(fields))).EnsureSuccessStatusCode();
        db.ChangeTracker.Clear();user=await db.DirectoryUsers.SingleAsync();
        Assert.True(user.AdNameManual);Assert.True(user.AdEmailManual);Assert.True(user.AdDepartmentManual);Assert.True(user.AdLocationManual);
        row.DisplayName="AD changed";row.Email="changed@example.invalid";row.Department="Teknik";row.Office="Korupark";
        await importer.RunAsync(Export(row),false,synchronize:true);
        Assert.Equal("Manual name",user.DisplayName);Assert.Equal("manual@example.invalid",user.Email);Assert.Null(user.DepartmentId);Assert.Equal(1,user.LocationId);
        var reset=await Form(client,path);
        (await client.PostAsync(path+"?handler=UseDirectory",new FormUrlEncodedContent(reset))).EnsureSuccessStatusCode();
        db.ChangeTracker.Clear();await importer.RunAsync(Export(row),false,synchronize:true);
        user=await db.DirectoryUsers.Include(u=>u.Department).Include(u=>u.Location).SingleAsync();
        Assert.Equal("AD changed",user.DisplayName);Assert.Equal("changed@example.invalid",user.Email);
        Assert.Equal("Teknik",user.Department!.Name);Assert.Equal("Korupark AVM",user.Location!.Name);
    }

    [Fact]
    public async Task LegacyAuditAdoptionPreservesCorrectionsAndStillUpdatesUnmodifiedFields()
    {
        using var app=new AppFactory();using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var row=Row();var importer=new DirectoryImport(db);await importer.RunAsync(Export(row),false);
        var user=await db.DirectoryUsers.SingleAsync();user.AdSyncInitialized=false;await db.SaveChangesAsync();
        user.Email="legacy-manual@example.invalid";await db.SaveChangesAsync();
        row.Email="ad-updated@example.invalid";row.DisplayName="New AD name";row.Department="Teknik";row.Office="Korupark";
        await importer.RunAsync(Export(row),false,synchronize:true);
        Assert.True(user.AdEmailManual);Assert.Equal("legacy-manual@example.invalid",user.Email);
        Assert.False(user.AdNameManual);Assert.Equal("New AD name",user.DisplayName);
        Assert.Equal("Teknik",user.Department!.Name);Assert.Equal("Korupark AVM",user.Location!.Name);
    }

    [Fact]
    public async Task MissingAdValuesArchivedAccountsAndGuidConflictsDoNotEraseOrResurrectUsers()
    {
        using var app=new AppFactory();using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var row=Row();var importer=new DirectoryImport(db);await importer.RunAsync(Export(row),false,synchronize:true);
        var user=await db.DirectoryUsers.SingleAsync();var dept=user.DepartmentId;var loc=user.LocationId;
        row.Email=null;row.Department=null;row.Office="unknown";
        await importer.RunAsync(Export(row),false,synchronize:true);
        Assert.Equal("ad@example.invalid",user.Email);Assert.Equal(dept,user.DepartmentId);Assert.Equal(loc,user.LocationId);
        var conflict=Row();var result=await importer.RunAsync(Export(conflict),false,synchronize:true);
        Assert.Equal(1,result.Conflicts);Assert.Single(await db.DirectoryUsers.ToListAsync());
        user.DeletedAtUtc=DateTime.UtcNow;user.IsActive=false;await db.SaveChangesAsync();
        var archived=await importer.RunAsync(Export(row),false,synchronize:true);
        Assert.Equal(1,archived.ArchivedSkipped);Assert.False(user.IsActive);Assert.NotNull(user.DeletedAtUtc);
    }

    [Fact]
    public async Task ScheduleSurvivesNewCoordinatorAndManualRequestMovesItForward()
    {
        using var app=new AppFactory();using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var row=Row();var reader=new Reader(_=>Task.FromResult(Export(row)));
        Assert.True(await Sync(db,reader).TickAsync(default));
        var state=await db.DirectorySyncStates.AsNoTracking().SingleAsync();
        Assert.NotNull(state.LastSuccessUtc);Assert.True(state.NextAttemptUtc>DateTime.UtcNow.AddMinutes(59));Assert.Null(state.LeaseToken);
        Assert.False(await Sync(db,reader).TickAsync(default));Assert.Equal(1,reader.Calls);
        Assert.True(await Sync(db,reader).RequestAsync("admin"));Assert.True(await Sync(db,reader).TickAsync(default));Assert.Equal(2,reader.Calls);
        var report=JsonSerializer.Deserialize<DirectoryImportReport>((await db.DirectorySyncStates.AsNoTracking().SingleAsync()).LastReportJson!);
        Assert.Equal(1,report!.Unchanged);
    }

    [Fact]
    public async Task ConcurrentWorkersAndManualRequestsCannotOverlapAndExpiredLeaseCanRecover()
    {
        using var app=new AppFactory();using var first=app.Services.CreateScope();using var second=app.Services.CreateScope();
        var db1=first.ServiceProvider.GetRequiredService<PrintDbContext>();var db2=second.ServiceProvider.GetRequiredService<PrintDbContext>();
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var row=Row();
        var reader=new Reader(async ct=>{started.TrySetResult();await release.Task.WaitAsync(ct);return Export(row);});
        var task=Sync(db1,reader).TickAsync(default);await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(await Sync(db2,reader).TickAsync(default));Assert.False(await Sync(db2,reader).RequestAsync("admin"));
        release.SetResult();Assert.True(await task);Assert.Equal(1,reader.Calls);
        await db2.DirectorySyncStates.ExecuteUpdateAsync(s=>s.SetProperty(x=>x.LeaseToken,"dead-process")
            .SetProperty(x=>x.LeaseUntilUtc,DateTime.UtcNow.AddMinutes(-1)).SetProperty(x=>x.NextAttemptUtc,DateTime.UtcNow.AddMinutes(-1)));
        Assert.True(await Sync(db2,reader).TickAsync(default));Assert.Equal(2,reader.Calls);
    }

    [Theory]
    [InlineData("connection")][InlineData("empty")][InlineData("foreign")][InlineData("duplicate")][InlineData("stale")]
    public async Task FailedOrInvalidSnapshotKeepsDataLastSuccessAndSchedulesRetry(string error)
    {
        using var app=new AppFactory();using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var row=Row();Assert.True(await Sync(db,new Reader(_=>Task.FromResult(Export(row)))).TickAsync(default));
        var previous=(await db.DirectorySyncStates.AsNoTracking().SingleAsync()).LastSuccessUtc;
        var original=await db.DirectoryUsers.AsNoTracking().SingleAsync();
        var reader=new Reader(_=>
        {
            if(error=="connection")throw new IOException("test disconnect");
            var snapshot=Export(Row("new-user"));
            if(error=="empty")snapshot.Users=[];
            if(error=="foreign")snapshot.DomainDns="other.example";
            if(error=="duplicate")snapshot.Users.Add(snapshot.Users[0]);
            if(error=="stale")snapshot.ExportedUtc=DateTime.UtcNow.AddHours(-1);
            return Task.FromResult(snapshot);
        });
        var sync=Sync(db,reader);await sync.RequestAsync("admin");Assert.True(await sync.TickAsync(default));
        var state=await db.DirectorySyncStates.AsNoTracking().SingleAsync();
        Assert.Equal(previous,state.LastSuccessUtc);Assert.NotNull(state.LastError);Assert.Null(state.LeaseToken);
        Assert.InRange(state.NextAttemptUtc!.Value,DateTime.UtcNow.AddMinutes(4),DateTime.UtcNow.AddMinutes(6));
        Assert.Single(await db.DirectoryUsers.AsNoTracking().ToListAsync());Assert.Equal(original.DisplayName,(await db.DirectoryUsers.AsNoTracking().SingleAsync()).DisplayName);
        Assert.False(await sync.TickAsync(default));
    }

    [Fact]
    public async Task LegacyManualOrganizationIsPreservedEvenWhenOriginalImportKeptIt()
    {
        using var app=new AppFactory();using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var department=new Department{Name="Manual organization"};
        var user=new DirectoryUser{Account="sync-user",NormalizedAccount="SYNC-USER",DisplayName="Before",Department=department,LocationId=1};
        db.DirectoryUsers.Add(user);await db.SaveChangesAsync();
        var row=Row();var importer=new DirectoryImport(db);await importer.RunAsync(Export(row),false);
        row.Department="Teknik";row.Office="Korupark";
        await importer.RunAsync(Export(row),false,synchronize:true);
        Assert.True(user.AdDepartmentManual);Assert.True(user.AdLocationManual);
        Assert.Equal(department.Id,user.DepartmentId);Assert.Equal(1,user.LocationId);
    }

    [Fact]
    public async Task AccountsMissingFromSnapshotAreRetainedAndCancellationDoesNotApplyChanges()
    {
        using var app=new AppFactory();using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var first=Row();var second=Row("other-user");var importer=new DirectoryImport(db);
        await importer.RunAsync(Export(first,second),false,synchronize:true);
        await importer.RunAsync(Export(first),false,synchronize:true);
        Assert.Equal(2,await db.DirectoryUsers.CountAsync());Assert.All(await db.DirectoryUsers.ToListAsync(),u=>Assert.True(u.IsActive));
        var cancelled=new Reader(_=>throw new OperationCanceledException());
        Assert.True(await Sync(db,cancelled).TickAsync(default));
        var state=await db.DirectorySyncStates.AsNoTracking().SingleAsync();Assert.Null(state.LeaseToken);Assert.NotNull(state.LastError);
        Assert.Equal(2,await db.DirectoryUsers.CountAsync());
    }

    [Fact]
    public async Task DisabledConfigurationNeverReadsAdAndStatusPostRequiresAntiforgery()
    {
        using var app=new AppFactory();using var client=app.CreateClient();using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        var reader=new Reader(_=>throw new InvalidOperationException("must not read"));
        Assert.False(await Sync(db,reader,Config(false)).TickAsync(default));Assert.Equal(0,reader.Calls);
        Assert.Empty(await db.DirectorySyncStates.ToListAsync());
        Assert.Contains("AD senkronizasyonu",WebUtility.HtmlDecode(await client.GetStringAsync("/DirectorySync")));
        Assert.Equal(HttpStatusCode.BadRequest,(await client.PostAsync("/DirectorySync",new FormUrlEncodedContent(new Dictionary<string,string>()))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await client.PostAsync("/DirectorySync",new FormUrlEncodedContent(await Form(client,"/DirectorySync")))).StatusCode);
    }

    [Fact]
    public async Task EnabledStatusFormQueuesDurablyAndLiveStatusRenders()
    {
        using var app=new AppFactory();using var enabled=app.WithWebHostBuilder(b=>b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(
            new Dictionary<string,string?>{["DirectorySync:Enabled"]="true"})));
        using var client=enabled.CreateClient();
        var login=await Form(client,"/Login",new(){["Username"]="admin",["Password"]="12345"});
        (await client.PostAsync("/Login",new FormUrlEncodedContent(login))).EnsureSuccessStatusCode();
        (await client.PostAsync("/DirectorySync",new FormUrlEncodedContent(await Form(client,"/DirectorySync")))).EnsureSuccessStatusCode();
        using var scope=enabled.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<PrintDbContext>();
        Assert.NotNull((await db.DirectorySyncStates.SingleAsync()).NextAttemptUtc);
        var live=await client.GetAsync("/DirectorySync?handler=Live");live.EnsureSuccessStatusCode();
        Assert.NotNull(live.Headers.ETag);Assert.DoesNotContain("<!DOCTYPE",await live.Content.ReadAsStringAsync());
        Assert.True(await db.AuditEntries.AnyAsync(a=>a.Entity=="DirectorySync"));
    }
}
