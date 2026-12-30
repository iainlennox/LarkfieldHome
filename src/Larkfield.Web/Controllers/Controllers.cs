using Larkfield.Web.Data;
using Larkfield.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Web.Controllers;

[AllowAnonymous]
public class AccountController : Controller
{
    [HttpGet("/sign-in")]
    public IActionResult SignInPage() => View("SignIn", Persona.All);

    [HttpPost("/sign-in")]
    public async Task<IActionResult> SignInAs(string persona)
    {
        if (Persona.All.SingleOrDefault(p => p.Key == persona) is not { } person) return BadRequest();
        await HttpContext.SignInAsync(person.ToPrincipal(CookieAuthenticationDefaults.AuthenticationScheme));
        return Redirect(person.Role == Roles.Warehouse ? "/tasks" : "/");
    }

    [HttpPost("/sign-out")]
    public async Task<IActionResult> SignOutNow() { await HttpContext.SignOutAsync(); return Redirect("/sign-in"); }

    [HttpGet("/denied")]
    public IActionResult Denied() { Response.StatusCode = 403; return View(); }
}

[Authorize(Roles = Roles.Planner + "," + Roles.Manager)]
public class RiskController(RiskReportService reports, OpsDb db, TimeProvider clock, QualityIncidentService incidents) : Controller
{
    [HttpGet("/")]
    public async Task<IActionResult> Index()
    {
        ViewBag.OpenIncidents = await incidents.OpenCountAsync();   // only shown to managers, on the page
        return View(await reports.ThisWeekAsync());
    }

    /// <summary>Stands in for reading the warehouse system again: the quantities stay the same and the time is updated.</summary>
    [HttpPost("/stock/refresh")]
    public async Task<IActionResult> Refresh()
    {
        var now = clock.GetUtcNow();
        await db.Stock.ExecuteUpdateAsync(s => s.SetProperty(x => x.AsOf, now));
        TempData["Message"] = "Stock figures refreshed.";
        return Redirect("/");
    }
}

public record TransferForm(string ItemNo, string From, string To, int Quantity);

[Authorize(Roles = Roles.Planner + "," + Roles.Manager)]
public class TransfersController(TransferService transfers, OpsDb db) : Controller
{
    [HttpGet("/transfers")]
    public async Task<IActionResult> Index()
    {
        ViewBag.Failed = await db.Outbox.CountAsync(m => m.SentAt == null && m.Attempts >= OutboxDispatcher.MaxAttempts);
        return View(await db.Transfers.AsNoTracking().OrderByDescending(t => t.RequestedAt).ToListAsync());
    }

    [HttpGet("/transfers/new")]
    public Task<IActionResult> New(string itemNo = "", string from = "", string to = "", int quantity = 1) => FormAsync(new TransferForm(itemNo, from, to, quantity));

    [HttpPost("/transfers/new")]
    public async Task<IActionResult> Create(TransferForm form)
    {
        var problem = ModelState.IsValid
            ? await transfers.RequestAsync(form.ItemNo, form.From, form.To, form.Quantity, User.Identity!.Name!)
            : "Fill in every box, using a whole number for the quantity.";
        if (problem is null) { TempData["Message"] = "Transfer requested. A manager needs to approve it."; return Redirect("/transfers"); }

        ModelState.Clear();
        ModelState.AddModelError("", problem);
        return await FormAsync(form);
    }

    [HttpPost("/transfers/{id:guid}/approve")]
    public Task<IActionResult> Approve(Guid id) => DecideAsync(transfers.ApproveAsync(id, User.Identity!.Name!, User.IsInRole(Roles.Manager)), "Transfer approved. The warehouse has been asked to check the stock.");

    [HttpPost("/transfers/{id:guid}/reject")]
    public Task<IActionResult> Reject(Guid id) => DecideAsync(transfers.RejectAsync(id, User.Identity!.Name!, User.IsInRole(Roles.Manager)), "Transfer rejected.");

    private async Task<IActionResult> DecideAsync(Task<string?> decision, string success)
    {
        var problem = await decision;
        TempData[problem is null ? "Message" : "Problem"] = problem ?? success;
        return Redirect("/transfers");
    }

    private async Task<IActionResult> FormAsync(TransferForm form)
    {
        ViewBag.Items = await db.Items.AsNoTracking().OrderBy(i => i.Name).ToListAsync();
        return View("New", form);
    }
}

[Authorize(Roles = Roles.Warehouse)]
public class TasksController(TransferService transfers, OpsDb db) : Controller
{
    private string? Warehouse => User.FindFirst("warehouse")?.Value;

    [HttpGet("/tasks")]
    public async Task<IActionResult> Index() => View(await db.Tasks.AsNoTracking().Where(t => t.Warehouse == Warehouse).OrderBy(t => t.Counted != null).ToListAsync());

    [HttpPost("/tasks/{id:guid}/complete")]
    public async Task<IActionResult> Complete(Guid id, int? counted)
    {
        var problem = counted is null ? "Enter the number you counted." : await transfers.CompleteCheckAsync(id, counted.Value, User.Identity!.Name!, Warehouse);
        TempData[problem is null ? "Message" : "Problem"] = problem ?? "Count recorded.";
        return Redirect("/tasks");
    }
}

[Authorize(Roles = Roles.Warehouse)]   // planners and managers are sent to /denied by the cookie's AccessDeniedPath
public class DamageController(QualityIncidentService incidents, OpsDb db, PhotoStore photos, PendingPhotoStore pendingStore, PhotoUploadService uploads) : Controller
{
    private string? Warehouse => User.FindFirst("warehouse")?.Value;

    /// <summary>The report page. The "no-draft" note tells the worker that no description could be drafted from the photographs and they must write it themselves.</summary>
    [HttpGet("/damage")]
    public async Task<IActionResult> Index(string? note)
    {
        if (note == "no-draft") TempData["Problem"] = QualityIncidentService.DraftingUnavailable;
        ViewBag.Items = await db.Items.AsNoTracking().OrderBy(i => i.Name).ToListAsync();
        var draft = incidents.DraftFor(User.Identity!.Name!);
        return View(new DamageForm(draft?.ItemNo ?? "", draft?.Quantity ?? 1, draft?.Reason ?? "", draft?.Description ?? "", draft?.Photos ?? []));
    }

    /// <summary>The one form on /damage posts here whatever button was pressed; the hidden "action" field says which.
    /// Every action reads the warehouse solely from the sign-in claim and ignores anything else posted (AC2):
    /// "upload" attaches the photographs and drafts an empty description only, "remove" drops a photograph and
    /// deletes its file, "submit" files exactly the description in the box (AC4, AC5).</summary>
    [HttpPost("/damage")]
    public async Task<IActionResult> Handle(string action, string itemNo, string? quantity, string reason, string description, List<IFormFile>? photos)
    {
        var user = User.Identity!.Name!;
        if (action == "remove")
        {
            if (int.TryParse(Request.Form["removeIndex"], out var index))
                incidents.RemovePendingPhoto(user, index);   // "Remove" beside a photograph deletes its file from disk
            // The unfinished report must never list a photograph whose file is gone: resync it with what remains.
            if (incidents.DraftFor(user) is { } draft) incidents.SaveDraft(user, draft with { Photos = [.. incidents.PendingPhotosFor(user)] });
            return Redirect("/damage");   // everything typed survives: the report itself was never touched
        }

        // Validate every incoming file first — type by magic bytes, size, then the count against what is already attached.
        // A refusal stores nothing at all: no partial upload ever reaches the disk.
        var problem = action == "upload" ? await PhotoUploadService.ValidateAsync(photos, incidents.PendingPhotosFor(user).Count) : null;
        IReadOnlyList<string> pendingPhotos = incidents.PendingPhotosFor(user);
        if (problem is null && (photos?.Any(f => f.Length > 0) ?? false))
        {
            var addresses = await uploads.SaveAllAsync(photos);   // all-or-nothing: everything passed validation before this
            pendingPhotos = incidents.AttachPending(user, addresses);
        }

        var trimmed = description ?? string.Empty;
        var parsed = int.TryParse(quantity, out var qty) ? qty : 0;
        // Drafting happens once photographs are attached and only on an upload. It fills an empty description only;
        // the worker's own words always win, and filing stores exactly what is in the box when they press submit.
        var drafted = action == "upload" && problem is null && pendingPhotos.Count > 0 && trimmed.Trim().Length == 0
            ? await incidents.DraftDescriptionAsync(user, itemNo, parsed, reason)
            : null;

        if (action == "submit") return await FileAsync(user, itemNo, quantity, reason, description ?? string.Empty, pendingPhotos);

        // Uploading keeps whatever has been typed: with files or not, the report is saved back. Removing first, then saving, preserves both.
        incidents.SaveDraft(user, new DamageDraft(itemNo, parsed, reason, trimmed.Trim() is { Length: > 0 } typed ? typed : drafted ?? trimmed, [.. pendingPhotos]));

        // With photographs attached but nothing drafted and no description typed, the worker is told to write it themselves.
        if (problem is not null) return await Redisplay(new DamageForm(itemNo, parsed, reason, trimmed, [.. pendingPhotos]), problem);
        return Redirect(drafted is null && pendingPhotos.Count > 0 && trimmed.Trim().Length == 0 ? "/damage?note=no-draft" : "/damage");
    }

    private async Task<IActionResult> FileAsync(string user, string itemNo, string? quantity, string reason, string description, IReadOnlyList<string> pendingPhotos)
    {
        // The photographs were attached by the upload button and live as real files until submit only approves them.
        var valid = int.TryParse(quantity, out var qty) && qty >= 1 && !string.IsNullOrWhiteSpace(description);
        var problem = valid
            ? await incidents.FileAsync(itemNo, Warehouse!, qty, reason, description.Trim(), pendingPhotos, user)   // the warehouse comes from the claim, never the form
            : "Fill in every box, using a whole number for the quantity.";
        if (problem is not null) return await Redisplay(new DamageForm(itemNo, int.TryParse(quantity, out var n) ? n : 0, reason, description, [.. pendingPhotos]), problem);

        var incident = db.Incidents.Single(i => i.ReportedBy == user && i.Warehouse == Warehouse && i.Status == IncidentStatus.Open && i.ItemNo == itemNo);
        incidents.DiscardDraft(user);
        pendingStore.Discard(user);   // the files now belong to the incident; they are kept on disk
        TempData["Message"] = "Incident filed.";
        return Redirect($"/incidents/{incident.Id}");
    }

    [HttpPost("/damage/discard")]
    public IActionResult Discard()
    {
        var user = User.Identity!.Name!;
        foreach (var path in incidents.PendingPhotosFor(user)) photos.Delete(path);   // discarding deletes its photographs
        pendingStore.Discard(user);
        incidents.DiscardDraft(user);
        return Redirect("/damage");
    }

    private async Task<IActionResult> Redisplay(DamageForm form, string? problem)
    {
        ModelState.Clear();
        if (problem is not null) foreach (var error in problem.Split('\n')) if (error.Length > 0) ModelState.AddModelError("", error);
        ViewBag.Items = await db.Items.AsNoTracking().OrderBy(i => i.Name).ToListAsync();
        return View("Index", form);
    }
}

public record DamageForm(string ItemNo, int Quantity, string Reason, string Description, List<string> Photos);

[Authorize]   // every signed-in role; warehouse staff are limited to their own warehouse below
public class IncidentsController(QualityIncidentService incidents, OpsDb db, PhotoStore photos) : Controller
{
    private string? Warehouse => User.FindFirst("warehouse")?.Value;
    private bool IsWarehouseRole => User.IsInRole(Roles.Warehouse);

    [HttpGet("/incidents")]
    public async Task<IActionResult> Index()
    {
        var query = db.Incidents.AsNoTracking().OrderByDescending(i => i.ReportedAt).AsQueryable();
        if (IsWarehouseRole) query = query.Where(i => i.Warehouse == Warehouse);
        var visible = await query.ToListAsync();
        ViewBag.OpenCount = await incidents.OpenCountAsync();
        return View(visible);
    }

    [HttpGet("/incidents/{id:guid}")]
    public async Task<IActionResult> Detail(Guid id)
    {
        var incident = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
        if (incident is null) return NotFound();
        if (IsWarehouseRole && incident.Warehouse != Warehouse) return Forbid();
        return View("Detail", incident);
    }

    /// <summary>Photographs are served only through here. The viewer must be able to see this incident — their own warehouse for
    /// warehouse staff; managers and planners both — or own the unfinished draft it belongs to. Anyone else is refused
    /// outright with 403 or 404, never bounced to another page.</summary>
    [HttpGet("/photos/{name}")]
    public async Task<IActionResult> Serve(string name)
    {
        var address = $"/photos/{name}";
        foreach (var incident in await db.Incidents.AsNoTracking().ToListAsync())
            if (incidents.PhotoPaths(incident.Id).Contains(address))
                return incidents.CanViewPhotos(incident, Warehouse, IsWarehouseRole)
                    ? PhysicalFileOrNotFound(name) : StatusCode(StatusCodes.Status403Forbidden);   // another warehouse's photograph

        // Nobody's filed it yet: it may still belong to the signed-in worker's own unfinished report. An anonymous visitor never gets past here.
        if (!User.Identity!.IsAuthenticated) return StatusCode(StatusCodes.Status403Forbidden);
        var user = User.Identity.Name!;
        if (!IsWarehouseRole || incidents.DraftFor(user)?.Photos.Contains(address) != true) return NotFound();
        return PhysicalFileOrNotFound(name);

        IActionResult PhysicalFileOrNotFound(string photoName) =>
            photos.FullPath(address) is { } path ? PhysicalFile(path, ContentTypeFor(path)) : NotFound();
    }

    private static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        _ => "image/jpeg"
    };

    [HttpPost("/incidents/{id:guid}/close")]
    public async Task<IActionResult> Close(Guid id)
    {
        var problem = await incidents.CloseAsync(id, User.Identity!.Name!, User.IsInRole(Roles.Manager));
        TempData[problem is null ? "Message" : "Problem"] = problem ?? "Incident closed.";
        return Redirect($"/incidents/{id}");
    }
}
