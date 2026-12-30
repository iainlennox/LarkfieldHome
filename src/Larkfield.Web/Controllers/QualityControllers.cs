using Larkfield.Web.Data;
using Larkfield.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Web.Controllers;

/// <summary>Every button on the report page posts the whole form, chosen files included, so the limits apply to all of them.</summary>
[Authorize(Roles = Roles.Warehouse)]
[ExplainLargeUploads(MaxRequestBytes), RequestSizeLimit(MaxRequestBytes), RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
public class DamageController(QualityIncidentService incidents, OpsDb db) : Controller
{
    // Room for five photographs of 10 MB, and for a few that are too large, so that they can be refused by name
    private const long MaxRequestBytes = 100 * 1024 * 1024;

    [HttpGet("/damage")]
    public Task<IActionResult> Index(bool tooLarge = false) =>
        PageAsync(tooLarge ? $"Those files are too large to upload. Each photograph can be up to {QualityIncidentService.MaxPhotoMegabytes} MB." : null);

    [HttpPost("/damage/save")]
    public async Task<IActionResult> Save(DamageForm form) { await incidents.SaveAsync(User, form); return NoContent(); }

    [HttpPost("/damage/upload")]
    public async Task<IActionResult> Upload(DamageForm form) => await AfterAsync(form, await incidents.UploadAsync(User, form), "Photographs uploaded.");

    [HttpPost("/damage/remove/{photo}")]
    public async Task<IActionResult> Remove(DamageForm form, [FromRoute] string photo) => await AfterAsync(form, await incidents.RemovePhotoAsync(User, form, photo), "Photograph removed.");

    [HttpPost("/damage/discard")]
    public async Task<IActionResult> Discard(DamageForm form) => await AfterAsync(form, await incidents.DiscardAsync(User, form), "Report discarded.");

    [HttpPost("/damage/submit")]
    public async Task<IActionResult> Submit(DamageForm form)
    {
        var problem = await incidents.SubmitAsync(User, form);
        if (problem is not null) return await AfterAsync(form, problem, "");
        TempData["Message"] = "Incident submitted.";
        return Redirect($"/incidents/{incidents.ReportFor(User).LastSubmitted}");
    }

    [HttpGet("/damage/photos/{photo}")]
    public IActionResult Photo(string photo) => this.PhotoFile(incidents.PhotoInReport(User, photo));

    private async Task<IActionResult> AfterAsync(DamageForm form, string? problem, string success)
    {
        if (problem is null) { TempData["Message"] = success; return Redirect("/damage"); }
        if (form.ReportId is { } id && id == incidents.ReportFor(User).LastSubmitted) { TempData["Problem"] = problem; return Redirect($"/incidents/{id}"); }
        return await PageAsync(problem);
    }

    private async Task<IActionResult> PageAsync(string? problem)
    {
        ModelState.Clear();
        if (problem is not null) ModelState.AddModelError("", problem);
        ViewBag.Items = await db.Items.AsNoTracking().OrderBy(i => i.Name).ToListAsync();
        return View("Index", incidents.ReportFor(User));
    }
}

[Authorize(Roles = Roles.Warehouse + "," + Roles.Planner + "," + Roles.Manager)]
public class IncidentsController(QualityIncidentService incidents, OpsDb db) : Controller
{
    [HttpGet("/incidents")]
    public async Task<IActionResult> Index()
    {
        if (User.IsInRole(Roles.Manager)) ViewBag.Open = await incidents.CountOpenAsync();
        ViewBag.Names = await db.Items.AsNoTracking().ToDictionaryAsync(i => i.ItemNo, i => i.Name);
        return View(await incidents.ListAsync(User));
    }

    [HttpGet("/incidents/{id:guid}")]
    public async Task<IActionResult> Details(Guid id)
    {
        if (await incidents.FindAsync(User, id) is not { } incident) return NotFound();
        ViewBag.Name = (await db.Items.FindAsync(incident.ItemNo))?.Name;
        return View(incident);
    }

    [HttpGet("/incidents/{id:guid}/photos/{photo}")]
    public async Task<IActionResult> Photo(Guid id, string photo) => this.PhotoFile(await incidents.PhotoInIncidentAsync(User, id, photo));

    [HttpPost("/incidents/{id:guid}/close"), Authorize(Roles = Roles.Manager)]
    public async Task<IActionResult> Close(Guid id)
    {
        var problem = await incidents.CloseAsync(User, id);
        TempData[problem is null ? "Message" : "Problem"] = problem ?? "Incident closed.";
        return Redirect($"/incidents/{id}");
    }
}

public static class PhotoResults
{
    /// <summary>Not cached, because the next person to sign in on the same computer might not be allowed to see it.</summary>
    public static IActionResult PhotoFile(this Controller controller, string? path)
    {
        if (path is null || !System.IO.File.Exists(path)) return controller.NotFound();
        controller.Response.Headers.CacheControl = "no-store";
        controller.Response.Headers.XContentTypeOptions = "nosniff";
        return controller.PhysicalFile(path, PhotoStore.ContentType(path));
    }
}

/// <summary>Sends an upload that's too large to read back to the page with a message. It runs before anything reads the form, including the antiforgery check.</summary>
public class ExplainLargeUploadsAttribute(long limit) : Attribute, IAuthorizationFilter, IOrderedFilter
{
    public int Order => 800;
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (context.HttpContext.Request.ContentLength > limit) context.Result = new RedirectResult("/damage?tooLarge=true");
    }
}

public static class IncidentText
{
    public static string Count(int open) => open == 1 ? "1 open incident" : $"{open} open incidents";
}
