using System.Collections.Concurrent;

namespace Larkfield.Web.Services;

/// <summary>What the report page posts. Quantity is text, so that whatever was typed can be shown again.</summary>
public class DamageForm
{
    public Guid? ReportId { get; set; }
    public string? ItemNo { get; set; }
    public string? Quantity { get; set; }
    public string? Reason { get; set; }
    public string? Description { get; set; }
    public List<IFormFile> Photos { get; set; } = [];
}

/// <summary>A worker's unfinished report. It isn't an incident until they submit it. Only QualityIncidentService changes it.</summary>
public class DamageReport
{
    /// <summary>Becomes the incident's Id. A page left open after submitting still has the old one, so it can't file the same report twice.</summary>
    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public Guid? LastSubmitted { get; private set; }
    public string? ItemNo { get; private set; }
    public string? Quantity { get; private set; }
    public string? Reason { get; private set; }
    public string? Description { get; private set; }
    /// <summary>File names in the photo store. The list is replaced and never changed, so a page can read it while another request is working.</summary>
    public IReadOnlyList<string> Photos { get; set; } = [];
    public SemaphoreSlim Gate { get; } = new(1, 1);

    private string? drafted;
    private IReadOnlyList<string>? draftedFrom;

    public bool NeedsDescription => string.IsNullOrWhiteSpace(Description);
    public bool DescriptionIsDraft => !NeedsDescription && Lines(Description) == Lines(drafted);
    public bool DraftIsOutOfDate => DescriptionIsDraft && draftedFrom != Photos;

    public void Keep(DamageForm form) => (ItemNo, Quantity, Reason, Description) = (form.ItemNo, form.Quantity, form.Reason, form.Description);

    public void Draft(string text) => (Description, drafted, draftedFrom) = (text, text, Photos);

    public void StartAgain(bool submitted)
    {
        if (submitted) LastSubmitted = Id;
        Id = Guid.CreateVersion7();
        Keep(new DamageForm());
        (Photos, drafted, draftedFrom) = ([], null, null);
    }

    // Browsers send a text area's line endings as CRLF
    private static string? Lines(string? text) => text?.ReplaceLineEndings("\n");
}

/// <summary>Unfinished reports are kept in memory, one for each worker, and are lost when the application stops.</summary>
public class DamageReportStore
{
    private readonly ConcurrentDictionary<string, DamageReport> all = new();
    public DamageReport For(string worker) => all.GetOrAdd(worker, _ => new DamageReport());
}

/// <summary>Photographs are files outside the web root. Their names are made up here and never come from the upload.</summary>
public class PhotoStore(string folder)
{
    public string PathOf(string name) => Path.Combine(folder, name);

    public static string ContentType(string name) => Path.GetExtension(name) == ".png" ? "image/png" : "image/jpeg";

    /// <summary>The extension to store a photograph with, taken from its content, or null if it isn't a JPEG or PNG by both name and content.</summary>
    public static async Task<string?> ExtensionAsync(IFormFile file)
    {
        if (Path.GetExtension(file.FileName).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png")) return null;
        var start = new byte[8];
        await using var stream = file.OpenReadStream();
        var read = await stream.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false);
        ReadOnlySpan<byte> found = start.AsSpan(0, read), png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], jpeg = [0xFF, 0xD8, 0xFF];
        return found.StartsWith(png) ? ".png" : found.StartsWith(jpeg) ? ".jpg" : null;
    }

    public async Task<string> SaveAsync(IFormFile file, string extension)
    {
        Directory.CreateDirectory(folder);
        var name = $"{Guid.NewGuid():n}{extension}";
        try
        {
            await using var target = File.Create(PathOf(name));
            await file.CopyToAsync(target);
        }
        catch { Delete(name); throw; }
        return name;
    }

    public void Delete(string name) => File.Delete(PathOf(name));

    public void DeleteAll() { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
}
