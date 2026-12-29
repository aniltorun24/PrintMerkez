using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PrintMerkez.Core;
using PrintMerkez.Web.Data;

namespace PrintMerkez.Web.Pages.Managers;

public class IndexModel(PrintDbContext db) : PageModel
{
    [BindProperty] public AssignmentInput Input { get; set; } = new();
    public List<Department> Departments { get; private set; } = [];
    public List<Location> Locations { get; private set; } = [];

    // Secim listesi: sadece onceden "Yonetici" rolu verilmis kisiler degil,
    // secili birim ve lokasyondaki tum aktif kullanicilar gosterilir.
    public List<DirectoryUser> Managers { get; private set; } = [];
    public List<ManagerAssignment> Assignments { get; private set; } = [];

    private async Task LoadAsync()
    {
        Departments = await db.Departments.AsNoTracking().OrderBy(d => d.Name).ToListAsync();
        Locations = await db.Locations.AsNoTracking().OrderBy(l => l.Name).ToListAsync();
        Managers = await db.DirectoryUsers.AsNoTracking()
            .Where(u => u.IsActive && u.DeletedAtUtc == null && u.DepartmentId != null && u.LocationId != null)
            .OrderBy(u => u.DisplayName).ToListAsync();
        Assignments = await db.ManagerAssignments.AsNoTracking()
            .Include(a => a.Department).Include(a => a.Location).Include(a => a.ManagerUser)
            .OrderBy(a => a.Department.Name).ThenBy(a => a.Location.Name)
            .Take(500).ToListAsync();
    }

    public Task OnGetAsync() => LoadAsync();

    public async Task<IActionResult> OnPostDeleteAsync(int assignmentId, int managerId, bool confirmed)
    {
        if (!confirmed || assignmentId <= 0 || managerId <= 0)
            return BadRequest("Atamayı silmek için onay gerekli.");

        await using var transaction = await db.Database.BeginTransactionAsync();
        var assignment = await db.ManagerAssignments.SingleOrDefaultAsync(a =>
            a.Id == assignmentId && a.ManagerUserId == managerId);
        if (assignment is null)
        {
            TempData["AssignmentWarning"] = "Atama değişmiş veya daha önce silinmiş. Liste güncellendi.";
            return RedirectToPage("Index");
        }

        db.ManagerAssignments.Remove(assignment);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        TempData["Success"] = "Yönetici ataması silindi. Kullanıcı hesabı ve rolü korundu.";
        return RedirectToPage("Index");
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await LoadAsync();

        if (!Departments.Any(d => d.Id == Input.DepartmentId))
            ModelState.AddModelError("Input.DepartmentId", "Departman bulunamadı.");
        if (!Locations.Any(l => l.Id == Input.LocationId))
            ModelState.AddModelError("Input.LocationId", "Lokasyon bulunamadı.");

        // Gercek veriyi tekrar sorgula: istemci tarafindaki filtreye asla guvenme.
        var recipient = await db.DirectoryUsers
            .SingleOrDefaultAsync(u => u.Id == Input.ManagerUserId && u.DeletedAtUtc == null);
        if (recipient is null)
            ModelState.AddModelError("Input.ManagerUserId", "Kullanıcı bulunamadı.");
        else if (Input.IsActive &&
                 (!recipient.IsActive ||
                  recipient.DepartmentId != Input.DepartmentId ||
                  recipient.LocationId != Input.LocationId ||
                  !NotificationLabels.IsEmail(recipient.Email)))
            ModelState.AddModelError("Input.ManagerUserId",
                "Seçilen lokasyon ve departmandan aktif, geçerli e-postalı bir kullanıcı seçin.");

        if (await db.ManagerAssignments.AnyAsync(a =>
                a.DepartmentId == Input.DepartmentId &&
                a.LocationId == Input.LocationId))
            ModelState.AddModelError("", "Bu departman ve lokasyon için bir atama var. Yeni bir yönetici atamak için önce mevcut atamayı silin.");

        if (!ModelState.IsValid) return Page();

        db.ManagerAssignments.Add(new ManagerAssignment
        {
            DepartmentId = Input.DepartmentId,
            LocationId = Input.LocationId,
            ManagerUserId = Input.ManagerUserId,
            IsActive = Input.IsActive
        });

        // Bildirim motoru OrganizationRole.Manager kontrol ettigi icin,
        // aktif bir alici atandiginda bu rol de ayni veritabani isleminde verilir.
        // Bu rol oturum acma veya uygulama yonetimi yetkisi vermez.
        if (Input.IsActive && recipient is not null && recipient.Role != OrganizationRole.Manager)
            recipient.Role = OrganizationRole.Manager;

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            ModelState.AddModelError("", "Atama kaydedilemedi. Aynı kapsamda başka kayıt oluşmuş olabilir.");
            return Page();
        }

        TempData["Success"] = "Yönetici ataması kaydedildi. Bekleyen bildirimler gönderim öncesinde tekrar doğrulanır.";
        return RedirectToPage("Index");
    }

    public class AssignmentInput
    {
        [Range(1, int.MaxValue)] public int DepartmentId { get; set; }
        [Range(1, int.MaxValue)] public int LocationId { get; set; }
        [Range(1, int.MaxValue)] public int ManagerUserId { get; set; }
        public bool IsActive { get; set; } = true;
    }
}
