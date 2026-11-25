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
    public int? EditingId { get; private set; }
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

    public async Task<IActionResult> OnGetAsync(int? id)
    {
        EditingId = id;
        await LoadAsync();
        if (id.HasValue)
        {
            var assignment = await db.ManagerAssignments.FindAsync(id.Value);
            if (assignment is null) return NotFound();
            Input = new()
            {
                DepartmentId = assignment.DepartmentId,
                LocationId = assignment.LocationId,
                ManagerUserId = assignment.ManagerUserId,
                IsActive = assignment.IsActive
            };
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int? id)
    {
        EditingId = id;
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
                a.LocationId == Input.LocationId &&
                (!id.HasValue || a.Id != id.Value)))
            ModelState.AddModelError("", "Bu departman ve lokasyon için atama var. Mevcut kaydı düzenleyin.");

        if (!ModelState.IsValid) return Page();

        var assignmentToSave = id.HasValue
            ? await db.ManagerAssignments.FindAsync(id.Value)
            : new ManagerAssignment();
        if (assignmentToSave is null) return NotFound();

        assignmentToSave.DepartmentId = Input.DepartmentId;
        assignmentToSave.LocationId = Input.LocationId;
        assignmentToSave.ManagerUserId = Input.ManagerUserId;
        assignmentToSave.IsActive = Input.IsActive;
        if (!id.HasValue) db.ManagerAssignments.Add(assignmentToSave);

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
