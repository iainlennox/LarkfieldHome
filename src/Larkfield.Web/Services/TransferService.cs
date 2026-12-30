using System.Text.Json;
using Larkfield.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Web.Services;

public record StockCheckRequested(Guid Id, string ItemNo, string From, int Quantity);

/// <summary>Every rule about transfers is here, so it applies to people, jobs and agents alike. Methods return a problem, or null.</summary>
public class TransferService(OpsDb db, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<string?> RequestAsync(string itemNo, string from, string to, int quantity, string user)
    {
        if (quantity <= 0) return "The quantity must be more than zero.";
        if (!Warehouses.All.Contains(from) || !Warehouses.All.Contains(to)) return "Choose one of our warehouses.";
        if (from == to) return "Choose two different warehouses.";
        if (await db.Items.FindAsync(itemNo) is null) return "That item doesn't exist.";
        if (await StockProblemAsync(itemNo, from, quantity) is { } problem) return problem;

        var transfer = new Transfer { Id = Guid.NewGuid(), ItemNo = itemNo, From = from, To = to, Quantity = quantity, RequestedBy = user, RequestedAt = Now };
        db.Transfers.Add(transfer);
        Audit(transfer, user, "Requested");
        await db.SaveChangesAsync();
        return null;
    }

    public async Task<string?> ApproveAsync(Guid id, string user, bool canApprove)
    {
        if (!canApprove) return "You don't have permission to approve transfers.";

        // One approval at a time, so two transfers can't both use the same free stock
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);

        var transfer = await db.Transfers.FindAsync(id);
        if (transfer is null) return "That transfer doesn't exist.";
        if (transfer.Status != TransferStatus.Proposed) return "That transfer has already been dealt with.";

        // The proposal may be hours old, so check the stock again now
        if (await StockProblemAsync(transfer.ItemNo, transfer.From, transfer.Quantity) is { } problem) return problem;

        transfer.Status = TransferStatus.Approved;
        transfer.DecidedBy = user;
        db.Outbox.Add(new OutboxMessage
        {
            Id = transfer.Id,
            Type = nameof(StockCheckRequested),
            Body = JsonSerializer.Serialize(new StockCheckRequested(transfer.Id, transfer.ItemNo, transfer.From, transfer.Quantity)),
            CreatedAt = Now
        });
        Audit(transfer, user, "Approved");
        return await SaveDecisionAsync(transaction.CommitAsync);
    }

    public async Task<string?> RejectAsync(Guid id, string user, bool canApprove)
    {
        if (!canApprove) return "You don't have permission to reject transfers.";
        var transfer = await db.Transfers.FindAsync(id);
        if (transfer is null) return "That transfer doesn't exist.";
        if (transfer.Status != TransferStatus.Proposed) return "That transfer has already been dealt with.";

        transfer.Status = TransferStatus.Rejected;
        transfer.DecidedBy = user;
        Audit(transfer, user, "Rejected");
        return await SaveDecisionAsync(_ => Task.CompletedTask);
    }

    /// <summary>Records what the warehouse counted, and whether it was enough.</summary>
    public async Task<string?> CompleteCheckAsync(Guid id, int counted, string user, string? userWarehouse)
    {
        if (counted < 0) return "The count can't be less than zero.";
        var task = await db.Tasks.FindAsync(id);
        if (task is null) return "That task doesn't exist.";
        if (task.Warehouse != userWarehouse) return "That task belongs to another warehouse.";
        if (task.Counted is not null) return "That task has already been completed.";

        var transfer = await db.Transfers.FindAsync(id);
        task.Counted = counted;
        task.CompletedBy = user;
        transfer!.Status = counted >= task.Quantity ? TransferStatus.Confirmed : TransferStatus.CountDiffers;
        Audit(transfer, user, $"Counted {counted}");
        return await SaveDecisionAsync(_ => Task.CompletedTask);
    }

    private async Task<string?> StockProblemAsync(string itemNo, string from, int quantity)
    {
        var stock = await db.Stock.AsNoTracking().SingleOrDefaultAsync(s => s.ItemNo == itemNo && s.Warehouse == from);
        if (stock is null) return $"{from} doesn't stock that item.";
        if (clock.GetUtcNow() - stock.AsOf > StockQueries.FreshFor) return $"The {from} stock figure is out of date. Refresh it first.";
        var free = await db.FreeAsync(itemNo, from);
        return free < quantity ? $"{from} has only {free} free." : null;
    }

    private async Task<string?> SaveDecisionAsync(Func<CancellationToken, Task> commit)
    {
        try
        {
            await db.SaveChangesAsync();
            await commit(CancellationToken.None);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return "Somebody else has just dealt with that.";
        }
    }

    private void Audit(Transfer transfer, string user, string action) =>
        db.Audit.Add(new AuditEntry { At = Now, User = user, Action = action, TransferId = transfer.Id });
}
