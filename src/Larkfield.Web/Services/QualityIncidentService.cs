using System.Collections.Concurrent;
using Larkfield.Web.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace Larkfield.Web.Services;

/// <summary>A worker's unfinished report, kept in memory like ConversationStore and lost when the application stops. It is not an incident; it holds photo file paths, never images.</summary>
public record DamageDraft(string ItemNo, int Quantity, string Reason, string Description, List<string> Photos);

/// <summary>Accepts uploaded photographs into the worker's unfinished report; every file is validated before anything reaches disk.</summary>
public class PhotoUploadService(PhotoStore photos)
{
    /// <summary>The photograph rules (Q12): JPEG or PNG checked against the file's actual content, ten megabytes each, five per report.</summary>
    public static readonly long MaxPhotoBytes = PhotoStore.MaxBytes;
    public static readonly int MaxPhotosPerReport = PhotoStore.MaxPerReport;

    /// <summary>Validates every incoming file first — type by magic bytes, then size — then counts against the ones already attached.
    /// Returns a problem string, or null when all are acceptable; nothing has been written yet.</summary>
    public static async Task<string?> ValidateAsync(List<IFormFile>? incoming, int alreadyAttached)
    {
        foreach (var file in (incoming ?? []).Where(f => f.Length > 0))
        {
            if (alreadyAttached >= MaxPhotosPerReport) return "At most five photographs can be attached to one report.";
            if (file.Length > MaxPhotoBytes) return $"Each photograph must be no larger than {MaxPhotoBytes / (1024 * 1024)} MB.";
            byte[] content;
            await using (var buffer = new MemoryStream())
            {
                await file.CopyToAsync(buffer);
                content = buffer.ToArray();
            }
            // The file's actual content decides whether it is a JPEG or a PNG, never its name: a magic-byte check.
            if (!IsJpegOrPng(content)) return "Photographs must be JPEG or PNG images.";
            alreadyAttached++;
        }
        return null;
    }

    /// <summary>The file's actual content decides whether it is a JPEG or a PNG, never its name: a magic-byte check.</summary>
    internal static bool IsJpegOrPng(byte[] content)
        => content.Length >= 3 && content[..3].SequenceEqual(new byte[] { 0xFF, 0xD8, 0xFF })          // JPEG starts with FFD8FF
            || content.Length >= 8 && content.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });   // PNG signature

    /// <summary>All-or-nothing: writes the accepted files only once the caller knows none was refused. Returns their serve addresses.</summary>
    public async Task<IReadOnlyList<string>> SaveAllAsync(List<IFormFile>? files)
    {
        var addresses = new List<string>();
        foreach (var file in (files ?? []).Where(f => f.Length > 0))
        {
            byte[] content;
            await using (var buffer = new MemoryStream())
            {
                await file.CopyToAsync(buffer);
                content = buffer.ToArray();
            }
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant() is ".png" ? ".png" : ".jpg";
            addresses.Add(await photos.SaveAsync(content, extension));
        }
        return addresses;
    }
}

/// <summary>The photographs between upload and submit: real files on disk, held per worker by serve address until the report is filed.</summary>
public class PendingPhotoStore
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> pending = new();
    public IReadOnlyList<string> For(string user) => pending.TryGetValue(user, out var p) ? p : [];
    public void Replace(string user, List<string> paths) => pending[user] = paths;

    /// <summary>Adds newly saved files to the worker's pending set.</summary>
    public IReadOnlyList<string> Add(string user, IEnumerable<string> addresses)
    {
        var merged = new List<string>(For(user));
        merged.AddRange(addresses);
        Replace(user, merged);
        return merged;
    }

    /// <summary>Removes the path at index from the worker's pending set and deletes its file from disk. Returns false when there was nothing to remove.</summary>
    public bool Remove(PhotoStore photos, string user, int index)
    {
        var current = For(user);
        if (index < 0 || index >= current.Count) return false;
        photos.Delete(current[index]);
        Replace(user, [.. current.Where((_, i) => i != index)]);
        return true;
    }

    public void Discard(string user) => pending.TryRemove(user, out _);
}

/// <summary>Where accepted photographs are stored: a folder inside the application directory, outside the web root (wwwroot), wiped whenever the database is deleted and refilled (per Q2).</summary>
public class PhotoStore(IWebHostEnvironment environment)
{
    public const long MaxBytes = 10 * 1024 * 1024;   // ten megabytes each
    public const int MaxPerReport = 5;               // five per report

    /// <summary>Serves photographs through relative addresses so the real storage location never appears in the page.</summary>
    private const string ServePrefix = "/photos/";

    /// <summary>The photos folder in the application directory — deliberately beside wwwroot, which is the web root.</summary>
    public string Folder => Path.Combine(environment.ContentRootPath, "Photos");

    public void EnsureFolder() => Directory.CreateDirectory(Folder);

    /// <summary>Deletes every stored photograph; called at start wherever the database is deleted and refilled.</summary>
    public void Clear()
    {
        if (!Directory.Exists(Folder)) return;
        foreach (var file in Directory.GetFiles(Folder)) File.Delete(file);
    }

    public string? FullPath(string? path)
    {
        if (path is null || !path.StartsWith(ServePrefix, StringComparison.Ordinal)) return null;
        var candidate = Path.GetFullPath(Path.Combine(Folder, Path.GetFileName(path)));   // names only, nothing traverses
        return candidate.StartsWith(Path.GetFullPath(Folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal) && File.Exists(candidate) ? candidate : null;
    }

    /// <summary>Writes validated bytes to the store and returns their serve address. Callers have already checked type, size and count.</summary>
    public async Task<string> SaveAsync(byte[] content, string extension)
    {
        EnsureFolder();
        var name = $"{Guid.NewGuid():N}{extension}";
        await using var target = File.Create(Path.Combine(Folder, name));
        await target.WriteAsync(content);
        return ServePrefix + name;
    }

    public void Delete(string? path)
    {
        var full = FullPath(path);
        if (full is not null) File.Delete(full);
    }
}

/// <summary>Each worker has one unfinished report at a time; it vanishes on submit, discard or restart.</summary>
public class DamageDraftStore
{
    private readonly ConcurrentDictionary<string, DamageDraft> drafts = new();
    public DamageDraft? For(string user) => drafts.GetValueOrDefault(user);
    public void Save(string user, DamageDraft draft) => drafts[user] = draft;
    public bool Discard(string user) => drafts.TryRemove(user, out _);
}

/// <summary>Remembers which photographs were attached to a filed incident, so pages can show them without a photo table.</summary>
public class FiledPhotos
{
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<string>> photos = new();
    public void Add(Guid incidentId, IReadOnlyList<string> paths) => photos[incidentId] = paths;
    public IReadOnlyList<string> For(Guid incidentId) => photos.TryGetValue(incidentId, out var p) ? p : [];

    /// <summary>Drops every remembrance of one incident, for when the test application restarts and its incidents are gone.</summary>
    public void Clear() => photos.Clear();
}

/// <summary>Every rule about quality incidents is here, mirroring TransferService. Methods return a problem string, or null.</summary>
public class QualityIncidentService(OpsDb db, TimeProvider clock, DamageDraftStore drafts, FiledPhotos filed, PhotoStore photos, PendingPhotoStore pending, ILogger<QualityIncidentService> logger, IChatClient? model = null)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>The message the worker sees when nothing was drafted — no model configured, or the call failed (AC4). Filing goes ahead either way.</summary>
    public const string DraftingUnavailable = "No description could be drafted from the photographs — please write it yourself.";

    /// <summary>Drafts a plain-English description from the attached photographs once they have been uploaded (AC5). The draft never overwrites
    /// one the worker had already written; if no model is configured, or the call fails, nothing is drafted and the worker writes it themselves.
    /// Returns the drafted text exactly as the model returned it, or null when nothing was drafted. The controller still shows what the worker typed:
    /// the draft only ever fills an empty textarea. Only the file names go to the model, never where the files are stored.</summary>
    public async Task<string?> DraftDescriptionAsync(string user, string itemNo, int quantity, string reason)
    {
        if (model is null) return null;   // with OPENROUTER_API_KEY unset there is no model at all
        try
        {
            var options = new ChatOptions
            {
                Instructions = "You are describing damaged stock for a warehouse incident record. Looking at these photographs, write a short, plain-English description of the damage. One or two sentences, nothing else."
            };
            var response = await model.GetResponseAsync(
                [new ChatMessage(ChatRole.User, [
                    .. PhotosAsData(pending.For(user), photos),
                    new TextContent($"The item is {itemNo}, {quantity} damaged, because: {reason}.")])],
                options);
            var text = string.Concat(response.Messages.SelectMany(m => m.Contents).OfType<TextContent>().Select(c => c.Text)).Trim();
            return text.Length == 0 ? null : text;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Drafting the incident description failed; the worker will write it themselves.");
            return null;   // a failing model must never disturb the report: the worker simply writes the description themselves
        }
    }

    /// <summary>The photographs attached to this report as image data for the model: the file name followed by the file's bytes.
    /// Only a file name goes out, never where on disk it lives.</summary>
    private static IEnumerable<AIContent> PhotosAsData(IEnumerable<string> addresses, PhotoStore photos)
    {
        foreach (var address in addresses)
            if (photos.FullPath(address) is { } path)
            {
                yield return new TextContent(Path.GetFileName(address));
                yield return new DataContent(File.ReadAllBytes(path), ContentTypeOf(path));
            }
    }

    internal static string ContentTypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        _ => "image/jpeg"
    };

    /// <summary>The photograph rules (Q12): JPEG or PNG checked against the file's actual content, ten megabytes each, five per report.</summary>
    public static readonly long MaxPhotoBytes = PhotoUploadService.MaxPhotoBytes;

    // The unfinished report, one per worker, held by this service — controllers never keep incident rules.
    public DamageDraft? DraftFor(string user) => drafts.For(user);
    public void SaveDraft(string user, DamageDraft draft) => drafts.Save(user, draft);
    public bool DiscardDraft(string user) => drafts.Discard(user);

    /// <summary>
    /// Files an incident the worker has approved. The caller supplies the warehouse from the sign-in claim, never from the form;
    /// every incident carries at least one photograph (Q1).
    /// </summary>
    public async Task<string?> FileAsync(string itemNo, string warehouse, int quantity, string reason, string description,
        IReadOnlyList<string>? photoPaths, string user)
    {
        if (quantity < 1) return "The quantity must be at least one.";
        if (await db.Items.FindAsync(itemNo) is null) return "That item doesn't exist.";
        if (string.IsNullOrWhiteSpace(description)) return "A description of the damage is required.";
        if (photoPaths is null || photoPaths.Count == 0) return "Attach a photograph before submitting. Every incident carries at least one.";   // Q1

        var id = Guid.NewGuid();
        db.Incidents.Add(new QualityIncident
        {
            Id = id,
            ItemNo = itemNo,
            Warehouse = warehouse,
            Quantity = quantity,
            Reason = reason,
            Status = IncidentStatus.Open,
            ReportedBy = user,
            ReportedAt = Now,
            Description = description   // exactly as given; nothing is substituted silently
        });
        await db.SaveChangesAsync();
        filed.Add(id, photoPaths ?? []);
        return null;
    }

    public IReadOnlyList<string> PhotoPaths(Guid incidentId) => filed.For(incidentId);

    /// <summary>The worker's photographs waiting to be filed: real files on disk, held by serve address until submit.</summary>
    public IReadOnlyList<string> PendingPhotosFor(string user) => pending.For(user);

    /// <summary>Folds the uploaded files into the worker's set of pending photographs once all have been saved.</summary>
    public IReadOnlyList<string> AttachPending(string user, IEnumerable<string> addresses) => pending.Add(user, addresses);

    /// <summary>"Remove" beside a photograph: drop it from the report and delete its file from disk. Returns true when something was removed.</summary>
    public bool RemovePendingPhoto(string user, int index) => pending.Remove(photos, user, index);

    /// <summary>Whether the signed-in viewer may see this incident's photographs: their own warehouse for warehouse staff; managers and planners alike.</summary>
    public bool CanViewPhotos(QualityIncident incident, string? userWarehouse, bool isWarehouseRole)
        => !isWarehouseRole || incident.Warehouse == userWarehouse;

    /// <summary>A manager closes an open incident once; the record keeps every earlier fact untouched.</summary>
    public async Task<string?> CloseAsync(Guid id, string user, bool canClose)
    {
        if (!canClose) return "You don't have permission to close incidents.";
        var incident = await db.Incidents.FindAsync(id);
        if (incident is null) return "That incident doesn't exist.";
        if (incident.Status != IncidentStatus.Open) return "That incident has already been dealt with.";

        incident.Status = IncidentStatus.Closed;
        incident.ReviewedBy = user;
        incident.ReviewedAt = Now;
        await db.SaveChangesAsync();
        return null;
    }

    public Task<int> OpenCountAsync() => db.Incidents.CountAsync(i => i.Status == IncidentStatus.Open);
}
