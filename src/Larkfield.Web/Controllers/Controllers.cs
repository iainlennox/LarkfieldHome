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
public class RiskController(RiskReportService reports, QualityIncidentService incidents, OpsDb db, TimeProvider clock) : Controller
{
    [HttpGet("/")]
    public async Task<IActionResult> Index()
    {
        if (User.IsInRole(Roles.Manager)) ViewBag.OpenIncidents = await incidents.CountOpenAsync();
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
