using System.Diagnostics;
using System.DirectoryServices.Protocols;
using System.Net;
using System.Security.Principal;

namespace PrintMerkez.Web.Services;

public interface IAdDirectoryReader
{
    Task<DirectoryExport> ReadAsync(CancellationToken ct);
}

// Read-only, integrated Windows authentication. No AD password is stored in application settings.
public sealed class AdDirectoryReader(IConfiguration config) : IAdDirectoryReader
{
    public Task<DirectoryExport> ReadAsync(CancellationToken ct) => Task.Run(() =>
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("AD senkronizasyonu Windows üzerinde çalışır.");
        var host = config["DirectorySync:Server"] ?? "trnavm.com";
        if (Uri.CheckHostName(host) != UriHostNameType.Dns || host.Contains(':'))
            throw new InvalidOperationException("Geçerli AD sunucu adı gerekli.");
        using var connection = new LdapConnection(new LdapDirectoryIdentifier(host, 389),
            CredentialCache.DefaultNetworkCredentials, AuthType.Negotiate) { Timeout = TimeSpan.FromSeconds(20) };
        connection.SessionOptions.ProtocolVersion = 3;
        connection.SessionOptions.Signing = true;
        connection.SessionOptions.Sealing = true;
        connection.SessionOptions.ReferralChasing = ReferralChasingOptions.None;
        var clock = Stopwatch.StartNew();
        connection.Bind();
        ct.ThrowIfCancellationRequested();
        var root = (SearchResponse)connection.SendRequest(new SearchRequest("", "(objectClass=*)", SearchScope.Base,
            "defaultNamingContext"));
        var baseDn = Text(root.Entries[0], "defaultNamingContext");
        if (!string.Equals(baseDn, "DC=trnavm,DC=com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("AD sunucusu beklenen trnavm.com alanına ait değil.");
        var users = new List<DirectoryExportUser>();
        var request = new SearchRequest(baseDn, "(&(objectCategory=person)(objectClass=user))", SearchScope.Subtree,
            "objectGUID", "sAMAccountName", "name", "displayName", "department", "physicalDeliveryOfficeName",
            "mail", "manager", "userAccountControl", "isCriticalSystemObject", "objectSid")
            { TimeLimit = TimeSpan.FromSeconds(20) };
        var paging = new PageResultRequestControl(500) { IsCritical = true };
        request.Controls.Add(paging);
        // Stay within the verified domain naming context; do not follow DNS/other-domain partitions.
        request.Controls.Add(new SearchOptionsControl(System.DirectoryServices.Protocols.SearchOption.DomainScope));
        var cookies = new HashSet<string>();
        do
        {
            ct.ThrowIfCancellationRequested();
            if (clock.Elapsed > TimeSpan.FromMinutes(2)) throw new TimeoutException("AD okuma süresi aşıldı.");
            var response = (SearchResponse)connection.SendRequest(request);
            if (response.ResultCode != ResultCode.Success || response.References.Count != 0)
                throw new InvalidOperationException("AD sorgusu eksik sonuç döndürdü; aktarım uygulanmadı.");
            foreach (SearchResultEntry entry in response.Entries)
            {
                var guid = entry.Attributes["objectGUID"]?[0] as byte[];
                var sid = entry.Attributes["objectSid"]?[0] as byte[];
                if (guid is null || sid is null || !int.TryParse(Text(entry, "userAccountControl"), out var flags))
                    throw new InvalidOperationException("AD kullanıcı kimliği veya aktiflik bilgisi eksik.");
                users.Add(new DirectoryExportUser
                {
                    ObjectGuid = new Guid(guid).ToString("D"), SamAccountName = Text(entry, "sAMAccountName"),
                    Name = Text(entry, "name"), DisplayName = Text(entry, "displayName"),
                    Department = Text(entry, "department"), Office = Text(entry, "physicalDeliveryOfficeName"),
                    Email = Text(entry, "mail"), Manager = Text(entry, "manager"), DistinguishedName = entry.DistinguishedName,
                    Sid = new SecurityIdentifier(sid, 0).Value, Enabled = (flags & 2) == 0,
                    CriticalSystem = Text(entry, "isCriticalSystemObject").Equals("TRUE", StringComparison.OrdinalIgnoreCase)
                });
            }
            if (users.Count > 20000) throw new InvalidOperationException("AD kullanıcı sınırı aşıldı; aktarım uygulanmadı.");
            var page = response.Controls.OfType<PageResultResponseControl>().SingleOrDefault()
                ?? throw new InvalidOperationException("AD sayfalama doğrulanamadı; aktarım uygulanmadı.");
            paging.Cookie = page.Cookie;
            if (paging.Cookie.Length > 0 && !cookies.Add(Convert.ToBase64String(paging.Cookie)))
                throw new InvalidOperationException("AD sayfalama tekrarı algılandı; aktarım uygulanmadı.");
        } while (paging.Cookie.Length > 0);
        ct.ThrowIfCancellationRequested();
        return new DirectoryExport
        {
            DomainDns = "trnavm.com", DomainNetBios = "TRNAVM", BaseDn = baseDn,
            ExportedUtc = DateTime.UtcNow, ExportedBy = WindowsIdentity.GetCurrent().Name, Users = users
        };
    }, ct);

    private static string Text(SearchResultEntry entry, string name) => entry.Attributes[name]?.Count > 0
        ? entry.Attributes[name]![0] is byte[] bytes ? System.Text.Encoding.UTF8.GetString(bytes) : entry.Attributes[name]![0].ToString() ?? ""
        : "";
}
