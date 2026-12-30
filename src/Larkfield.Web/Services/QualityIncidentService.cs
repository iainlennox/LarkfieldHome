using System.Collections.Concurrent;
using Larkfield.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Web.Services;

/// <summary>A worker's unfinished report, kept in memory like ConversationStore and lost when the application stops. It is not an incident.</summary>
public record DamageDraft(string ItemNo, int Quantity, string Reason, string Description, List<string> Photos);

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
}

/// <summary>Every rule about quality incidents is here, mirroring TransferService. Methods return a problem string, or null.</summary>
public class QualityIncidentService(OpsDb db, TimeProvider clock, DamageDraftStore drafts, FiledPhotos filed)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    // The unfinished report, one per worker, held by this service — controllers never keep incident rules.
    public DamageDraft? DraftFor(string user) => drafts.For(user);
    public void SaveDraft(string user, DamageDraft draft) => drafts.Save(user, draft);
    public bool DiscardDraft(string user) => drafts.Discard(user);

    /// <summary>
    /// Files an incident the worker has approved. The caller supplies the warehouse from the sign-in claim, never from the form;
    /// <paramref name="photoPaths"/> are accepted so callers can persist them alongside, but the row itself carries the facts and the description exactly as given.
    /// </summary>
    public async Task<string?> FileAsync(string itemNo, string warehouse, int quantity, string reason, string description,
        IReadOnlyList<string>? photoPaths, string user)
    {
        if (quantity < 1) return "The quantity must be at least one.";
        if (await db.Items.FindAsync(itemNo) is null) return "That item doesn't exist.";
        if (string.IsNullOrWhiteSpace(description)) return "A description of the damage is required.";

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