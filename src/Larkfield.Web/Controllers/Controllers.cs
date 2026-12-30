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
public class DamageController(QualityIncidentService incidents, OpsDb db) : Controller
{
    private string? Warehouse => User.FindFirst("warehouse")?.Value;

    [HttpGet("/damage")]
    public async Task<IActionResult> Index()
    {
        ViewBag.Items = await db.Items.AsNoTracking().OrderBy(i => i.Name).ToListAsync();
        var draft = incidents.DraftFor(User.Identity!.Name!);
        return View(new DamageForm(draft?.ItemNo ?? "", draft?.Quantity ?? 1, draft?.Reason ?? "", draft?.Description ?? "", draft?.Photos ?? []));
    }

    /// <summary>"Upload photographs": saves whatever has been typed plus the new files. Removing drops the chosen photograph.</summary>
    [HttpPost("/damage/upload")]
    public IActionResult Upload(string itemNo, int quantity, string reason, string description, List<IFormFile>? photos, int removeIndex = -1)
    {
        var user = User.Identity!.Name!;
        var draft = incidents.DraftFor(user) ?? new DamageDraft(itemNo, quantity, reason, description, []);
        var kept = new List<string>(draft.Photos);
        if (removeIndex >= 0 && removeIndex < kept.Count) kept.RemoveAt(removeIndex);   // nothing is removed from disk in this demo build
        foreach (var photo in (photos ?? []).Where(p => p.Length > 0))
            kept.Add($"/damage/photos/{Guid.NewGuid():N}{System.IO.Path.GetExtension(photo.FileName).ToLowerInvariant()}");

        incidents.SaveDraft(user, new DamageDraft(itemNo, quantity, reason, description, kept));
        return Redirect("/damage");
    }

    [HttpPost("/damage/submit")]
    public async Task<IActionResult> Submit(string itemNo, int quantity, string reason, string description)
    {
        var user = User.Identity!.Name!;
        // Photographs were attached by the upload button and live with the draft in the store; submit only approves them.
        var saved = incidents.DraftFor(user);
        var problem = ModelState.IsValid && !string.IsNullOrWhiteSpace(description) && (saved?.Photos.Count ?? 0) > 0
            ? await incidents.FileAsync(itemNo, Warehouse!, quantity, reason, description.Trim(), saved.Photos, user)
            : "Attach a photograph and describe the damage before submitting.";
        if (problem is not null) return await Redisplay(new DamageForm(itemNo, quantity, reason, description, saved?.Photos ?? []), problem);

        incidents.DiscardDraft(user);
        TempData["Message"] = "Incident filed.";
        var incident = await db.Incidents.OrderByDescending(i => i.ReportedAt).FirstAsync();
        return Redirect($"/incidents/{incident.Id}");
    }

    [HttpPost("/damage/discard")]
    public IActionResult Discard()
    {
        incidents.DiscardDraft(User.Identity!.Name!);
        return Redirect("/damage");
    }

    private async Task<IActionResult> Redisplay(DamageForm form, string problem)
    {
        ModelState.Clear();
        foreach (var error in problem.Split('\n')) if (error.Length > 0) ModelState.AddModelError("", error);
        ViewBag.Items = await db.Items.AsNoTracking().OrderBy(i => i.Name).ToListAsync();
        return View("Index", form);
    }
}

public record DamageForm(string ItemNo, int Quantity, string Reason, string Description, List<string> Photos);

[Authorize]   // every signed-in role; warehouse staff are limited to their own warehouse below
public class IncidentsController(QualityIncidentService incidents, OpsDb db) : Controller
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

    [HttpPost("/incidents/{id:guid}/close")]
    public async Task<IActionResult> Close(Guid id)
    {
        var problem = await incidents.CloseAsync(id, User.Identity!.Name!, User.IsInRole(Roles.Manager));
        TempData[problem is null ? "Message" : "Problem"] = problem ?? "Incident closed.";
        return Redirect($"/incidents/{id}");
    }
}
