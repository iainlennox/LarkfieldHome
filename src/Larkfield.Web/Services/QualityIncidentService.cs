using Larkfield.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Web.Services;

/// <summary>Every rule about quality incidents is here, mirroring TransferService. Methods return a problem string, or null.</summary>
public class QualityIncidentService(OpsDb db, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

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

        db.Incidents.Add(new QualityIncident
        {
            Id = Guid.NewGuid(),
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
        return null;
    }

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