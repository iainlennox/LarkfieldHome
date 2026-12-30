using System.Globalization;
using System.Security.Claims;
using Larkfield.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Web.Services;

/// <summary>Every rule about damage reports and quality incidents is here. Methods that change something return a problem, or null.</summary>
public class QualityIncidentService(OpsDb db, DamageReportStore reports, PhotoStore photos, DamageDescriber describer, TimeProvider clock)
{
    public const int MaxPhotos = 5;
    public const int MaxPhotoMegabytes = 10;
    private const string AlreadyClosed = "That incident has already been dealt with.";

    /// <summary>The warehouse somebody can report for. Null for anybody who isn't warehouse staff.</summary>
    private static string? WarehouseOf(ClaimsPrincipal user) => user.IsInRole(Roles.Warehouse) ? user.FindFirst("warehouse")?.Value : null;

    public DamageReport ReportFor(ClaimsPrincipal user) => reports.For(user.Identity!.Name!);

    /// <summary>Keeps what's been typed so far, in case the worker leaves the page.</summary>
    public Task<string?> SaveAsync(ClaimsPrincipal user, DamageForm form) => ChangeAsync(user, form, report =>
    {
        // This is sent in the background, so it can arrive after the report it belongs to has gone
        if (form.ReportId == report.Id) report.Keep(form);
        return Task.FromResult<string?>(null);
    });

    public async Task<string?> UploadAsync(ClaimsPrincipal user, DamageForm form)
    {
        var problem = await ChangeAsync(user, form, report =>
        {
            report.Keep(form);
            return form.Photos.Count == 0 ? Task.FromResult<string?>("Choose at least one photograph to upload.") : AddPhotosAsync(report, form.Photos);
        });
        if (problem is null) await DraftAsync(ReportFor(user));
        return problem;
    }

    public Task<string?> RemovePhotoAsync(ClaimsPrincipal user, DamageForm form, string photo) => ChangeAsync(user, form, report =>
    {
        report.Keep(form);
        if (!report.Photos.Contains(photo)) return Task.FromResult<string?>("That photograph has already been removed.");
        report.Photos = report.Photos.Where(p => p != photo).ToList();
        photos.Delete(photo);
        return Task.FromResult<string?>(null);
    });

    public Task<string?> DiscardAsync(ClaimsPrincipal user, DamageForm form) => ChangeAsync(user, form, report =>
    {
        var unwanted = report.Photos;
        report.StartAgain(submitted: false);
        foreach (var photo in unwanted) photos.Delete(photo);
        return Task.FromResult<string?>(null);
    });

    /// <summary>Files the report as an incident, with the description exactly as the worker sent it. Photographs chosen but not uploaded yet are included.</summary>
    public async Task<string?> SubmitAsync(ClaimsPrincipal user, DamageForm form)
    {
        var added = false;
        var problem = await ChangeAsync(user, form, async report =>
        {
            report.Keep(form);
            if (form.Photos.Count > 0)
            {
                if (await AddPhotosAsync(report, form.Photos) is { } refused) return refused;
                added = true;
            }

            if (string.IsNullOrEmpty(report.ItemNo)) return "Choose the damaged item.";
            if (await db.Items.FindAsync(report.ItemNo) is null) return "That item doesn't exist.";
            if (!int.TryParse(report.Quantity, NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var quantity))
                return "Enter how many are damaged, as a whole number.";
            if (quantity < 1) return "The quantity must be at least one.";
            if (string.IsNullOrWhiteSpace(report.Reason)) return "Enter why the stock was damaged.";
            if (report.Photos.Count == 0) return "Upload at least one photograph of the damage.";
            if (report.NeedsDescription) return "The incident needs a description of the damage. Check it before you submit.";

            db.QualityIncidents.Add(new QualityIncident
            {
                Id = report.Id, ItemNo = report.ItemNo, Warehouse = WarehouseOf(user)!, Quantity = quantity, Reason = report.Reason,
                Description = report.Description!, Photos = [.. report.Photos], ReportedBy = user.Identity!.Name!, ReportedAt = clock.GetUtcNow().UtcDateTime
            });
            await db.SaveChangesAsync();
            report.StartAgain(submitted: true);
            return null;
        });
        if (problem is not null && added) await DraftAsync(ReportFor(user));
        return problem;
    }

    /// <summary>The path of a photograph in the user's own unfinished report.</summary>
    public string? PhotoInReport(ClaimsPrincipal user, string photo) => ReportFor(user).Photos.Contains(photo) ? photos.PathOf(photo) : null;

    public async Task<string?> PhotoInIncidentAsync(ClaimsPrincipal user, Guid id, string photo) =>
        (await FindAsync(user, id))?.Photos.Contains(photo) == true ? photos.PathOf(photo) : null;

    /// <summary>The incidents this person can see, newest first.</summary>
    public Task<List<QualityIncident>> ListAsync(ClaimsPrincipal user) =>
        VisibleTo(user).OrderByDescending(i => i.ReportedAt).ThenByDescending(i => i.Id).ToListAsync();

    /// <summary>Null whether the incident is hidden or doesn't exist, so it gives nothing away.</summary>
    public Task<QualityIncident?> FindAsync(ClaimsPrincipal user, Guid id) => VisibleTo(user).SingleOrDefaultAsync(i => i.Id == id);

    public Task<int> CountOpenAsync() => db.QualityIncidents.CountAsync(i => i.Status == IncidentStatus.Open);

    public async Task<string?> CloseAsync(ClaimsPrincipal user, Guid id)
    {
        if (!user.IsInRole(Roles.Manager)) return "You don't have permission to close incidents.";
        var incident = await db.QualityIncidents.FindAsync(id);
        if (incident is null) return "That incident doesn't exist.";
        if (incident.Status != IncidentStatus.Open) return AlreadyClosed;

        incident.Status = IncidentStatus.Closed;
        incident.ReviewedBy = user.Identity!.Name!;
        incident.ReviewedAt = clock.GetUtcNow().UtcDateTime;
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return AlreadyClosed; }
        return null;
    }

    private IQueryable<QualityIncident> VisibleTo(ClaimsPrincipal user)
    {
        var all = db.QualityIncidents.AsNoTracking();
        if (user.IsInRole(Roles.Manager) || user.IsInRole(Roles.Planner)) return all;
        var warehouse = WarehouseOf(user);
        return all.Where(i => i.Warehouse == warehouse);
    }

    /// <summary>One change at a time for each worker, so two requests can't both add a fifth photograph or file the same report.</summary>
    private async Task<string?> ChangeAsync(ClaimsPrincipal user, DamageForm form, Func<DamageReport, Task<string?>> change)
    {
        if (WarehouseOf(user) is null) return "Only warehouse staff can report damaged stock.";
        var report = ReportFor(user);
        await report.Gate.WaitAsync();
        try
        {
            if (form.ReportId is { } id && id == report.LastSubmitted) return "That report has already been submitted.";
            return await change(report);
        }
        finally { report.Gate.Release(); }
    }

    /// <summary>Adds all of the photographs or none of them.</summary>
    private async Task<string?> AddPhotosAsync(DamageReport report, List<IFormFile> files)
    {
        if (report.Photos.Count + files.Count > MaxPhotos) return $"An incident can have up to {MaxPhotos} photographs. None of those were added.";

        var extensions = new List<string>();
        foreach (var file in files)
        {
            if (file.Length > MaxPhotoMegabytes * 1024 * 1024) return $"{file.FileName} is over {MaxPhotoMegabytes} MB. No photographs were added.";
            if (await PhotoStore.ExtensionAsync(file) is not { } extension) return $"{file.FileName} isn't a JPEG or PNG photograph. No photographs were added.";
            extensions.Add(extension);
        }

        var saved = new List<string>();
        try { foreach (var (file, extension) in files.Zip(extensions)) saved.Add(await photos.SaveAsync(file, extension)); }
        catch { saved.ForEach(photos.Delete); throw; }
        report.Photos = [.. report.Photos, .. saved];
        return null;
    }

    /// <summary>
    /// Drafts a description, unless the worker has written one. The model can be slow, so the worker's report isn't locked while it's
    /// working, and the draft is dropped if the report has changed by the time it arrives.
    /// </summary>
    private async Task DraftAsync(DamageReport report)
    {
        bool Wanted() => report.NeedsDescription || report.DescriptionIsDraft;
        var (id, from) = (report.Id, report.Photos);
        if (from.Count == 0 || !Wanted() || await describer.DescribeAsync(from) is not { } text) return;

        await report.Gate.WaitAsync();
        try { if (report.Id == id && report.Photos == from && Wanted()) report.Draft(text); }
        finally { report.Gate.Release(); }
    }
}
