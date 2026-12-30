using Larkfield.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Web.Services;

public static class StockQueries
{
    /// <summary>Stock older than this is shown, but can't be used to move goods.</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromHours(1);

    /// <summary>Stock on hand that isn't needed for an open order or an approved transfer.</summary>
    public static async Task<int> FreeAsync(this OpsDb db, string itemNo, string warehouse)
    {
        var onHand = await db.Stock.Where(s => s.ItemNo == itemNo && s.Warehouse == warehouse).SumAsync(s => s.OnHand);
        var ordered = await db.SalesLines.Where(l => l.ItemNo == itemNo && l.Warehouse == warehouse && !l.Shipped).SumAsync(l => l.Quantity);
        var leaving = await db.Transfers
            .Where(t => t.ItemNo == itemNo && t.From == warehouse && t.Status != TransferStatus.Proposed && t.Status != TransferStatus.Rejected)
            .SumAsync(t => t.Quantity);
        return Math.Max(0, onHand - ordered - leaving);
    }
}
