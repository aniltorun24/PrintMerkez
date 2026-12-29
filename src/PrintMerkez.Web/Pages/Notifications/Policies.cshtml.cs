using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PrintMerkez.Core;
using PrintMerkez.Web.Data;
namespace PrintMerkez.Web.Pages.Notifications;
public class PoliciesModel(PrintDbContext db):PageModel
{
    [BindProperty]public PolicyInput Input{get;set;}=new();
    public int? EditingId{get;private set;}
    public List<UsageAlertPolicy> Policies{get;private set;}=[];
    private async Task LoadAsync()=>Policies=await db.UsageAlertPolicies.AsNoTracking().OrderBy(p=>p.Name).ToListAsync();
    public async Task<IActionResult> OnGetAsync(int? id)
    {
        EditingId = id;
        await LoadAsync();
        if (!id.HasValue)
        {
            Input = new() { Period = UsagePeriod.PerJob, Threshold = 10 };
            return Page();
        }
        var p = await db.UsageAlertPolicies.FindAsync(id.Value);
        if (p is null) return NotFound();
        Input = new() { Name = p.Name, Period = p.Period, Threshold = p.Threshold, Source = p.Source, IsActive = p.IsActive };
        return Page();
    }
    public async Task<IActionResult> OnPostAsync(int? id)
    {
        EditingId=id;await LoadAsync();Input.Name=Input.Name?.Trim()??"";
        if(await db.UsageAlertPolicies.AnyAsync(p=>p.Name==Input.Name&&(!id.HasValue||p.Id!=id.Value)))ModelState.AddModelError("Input.Name","Bu kural adı kullanılıyor.");
        var policy=id.HasValue?await db.UsageAlertPolicies.FindAsync(id.Value):new UsageAlertPolicy();if(policy is null)return NotFound();
        if (Input.Period is not (UsagePeriod.Monthly or UsagePeriod.PerJob))
            ModelState.AddModelError("Input.Period", "Tek baskı işi veya aylık toplam seçin.");
        if (id.HasValue && (policy.Source != Input.Source || policy.Period != Input.Period)
            && await db.UsageNotifications.AnyAsync(n => n.PolicyId == id))
            ModelState.AddModelError("", "Bildirim oluşmuş kuralın kaynağı veya dönemi değiştirilemez. Yeni kural ekleyin.");
        if (Input.IsActive && Input.Period == UsagePeriod.PerJob &&
            Policies.Any(p => p.Id != id && p.IsActive && p.Period == Input.Period &&
                              p.Threshold == Input.Threshold && p.Source == Input.Source))
            ModelState.AddModelError("Input.Threshold", "Bu kaynak ve eşik için aktif bir tek baskı işi kuralı var.");
        if(!ModelState.IsValid)return Page();
        policy.Name=Input.Name;policy.Threshold=Input.Threshold;policy.Source=Input.Source;policy.IsActive=Input.IsActive;policy.Period=Input.Period;
        if(!id.HasValue)db.UsageAlertPolicies.Add(policy);
        try{await db.SaveChangesAsync();}catch(DbUpdateException){ModelState.AddModelError("","Kural kaydedilemedi; aynı adla başka işlem yapılmış olabilir.");return Page();}
        TempData["Success"] = Input.Period == UsagePeriod.PerJob
            ? "Tek baskı işi kuralı kaydedildi."
            : "Aylık uyarı kuralı kaydedildi. Bildirim ekranında mevcut ayı değerlendirebilirsiniz.";
        return RedirectToPage("Policies", new { id = (int?)null });
    }
    public class PolicyInput
    {
        [Required(ErrorMessage="Kural adı gerekli."),StringLength(100)]public string Name{get;set;}="";
        [Range(1,1_000_000_000,ErrorMessage="Eşik 1–1.000.000.000 arasında olmalı.")]public int Threshold{get;set;}=500;
        public UsagePeriod Period { get; set; } = UsagePeriod.Monthly;
        [EnumDataType(typeof(EventSource))]public EventSource Source{get;set;}=EventSource.WindowsPrintService;
        public bool IsActive{get;set;}=true;
    }
}
