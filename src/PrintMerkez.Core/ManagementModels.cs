using System.ComponentModel.DataAnnotations;
namespace PrintMerkez.Core;

public sealed class Department
{
    public int Id { get; set; }
    [Required, StringLength(80)] public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

// Directory metadata only. This is not a login account or authentication provider.
public sealed class DirectoryUser
{
    public int Id { get; set; }
    [Required, StringLength(160)] public string Account { get; set; } = "";
    [Required, StringLength(160)] public string NormalizedAccount { get; set; } = "";
    [Required, StringLength(120)] public string DisplayName { get; set; } = "";
    public int? DepartmentId { get; set; }
    public Department? Department { get; set; }
    [StringLength(254), EmailAddress] public string? Email { get; set; }
    public OrganizationRole Role { get; set; }
    public int? LocationId { get; set; }
    public Location? Location { get; set; }
    public bool IsActive { get; set; } = true;
    public static string Normalize(string account) => account.Trim().ToUpperInvariant();
    [StringLength(36)] public string? AdObjectGuid { get; set; }
    [StringLength(80)] public string? AdDomain { get; set; }
    [StringLength(160)] public string? AdSamAccountName { get; set; }
    [StringLength(1024)] public string? AdDistinguishedName { get; set; }
    [StringLength(256)] public string? AdDepartment { get; set; }
    [StringLength(256)] public string? AdOffice { get; set; }
    public DateTime? AdImportedAtUtc { get; set; }
    public DateTime? DeletedAtUtc { get; set; }
    public bool AdSyncInitialized { get; set; }
    public bool AdNameManual { get; set; }
    public bool AdEmailManual { get; set; }
    public bool AdDepartmentManual { get; set; }
    public bool AdLocationManual { get; set; }
}

public sealed class DirectorySyncState
{
    public int Id { get; set; } = 1;
    public DateTime? LastAttemptUtc { get; set; }
    public DateTime? LastSuccessUtc { get; set; }
    public DateTime? NextAttemptUtc { get; set; }
    public string? LeaseToken { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public string? LastError { get; set; }
    public string? LastReportJson { get; set; }
}

public sealed class PrinterHealthSnapshot
{
    public int Id { get; set; }
    public DateTime? LastAttemptUtc { get; set; }
    public DateTime? LastSuccessUtc { get; set; }
    public DateTime? NextCheckUtc { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public string? Address { get; set; }
    public string? DataJson { get; set; }
    public string? Error { get; set; }
}

// Append-only rate versions. Amounts are integer kurus, never binary floating-point.
public sealed class CostTariff
{
    public int Id { get; set; }
    public int PrinterId { get; set; }
    public Printer Printer { get; set; } = null!;
    public DateTime EffectiveFromUtc { get; set; }
    [Range(0, 1_000_000)] public int MonochromeKurus { get; set; }
    [Range(0, 1_000_000)] public int ColorKurus { get; set; }
}

public enum CostState { NotCalculated, Calculated, MissingMetadata, NoTariff, NotChargeable }

public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string Actor { get; set; } = "";
    public string Entity { get; set; } = "";
    public string EntityKey { get; set; } = "";
    public string Action { get; set; } = "";
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
}
