using Larkfield.Web.Data;
using Larkfield.Web.Domain;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Web.Services;

public record RiskRow(
    string Warehouse, string OrderNo, string Customer, string ItemNo, string ItemName, int Quantity, int Short, DateOnly DueDate,
    string Reason, string OtherWarehouse, int FreeElsewhere, int AlreadyRequested, DateTimeOffset StockAsOf)
{
    public int Suggested => Math.Min(Short - AlreadyRequested, FreeElsewhere);
}

public record RiskReport(DateOnly From, DateOnly To, int OpenLines, List<RiskRow> Rows, Dictionary<string, DateTimeOffset> OldestStock);

public class RiskReportService(OpsDb db, TimeProvider clock)
{
    /// <summary>Orders due by Friday of the current week, overdue ones included.</summary>
    public async Task<Evidence<RiskReport>> ThisWeekAsync()
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var friday = today.AddDays(((int)DayOfWeek.Friday - (int)today.DayOfWeek + 7) % 7);

        var lines = await db.SalesLines.AsNoTracking().Where(l => !l.Shipped && l.DueDate <= friday).ToListAsync();
        var stock = await db.Stock.AsNoTracking().ToListAsync();
        var purchases = await db.PurchaseLines.AsNoTracking().ToListAsync();
        var names = await db.Items.AsNoTracking().ToDictionaryAsync(i => i.ItemNo, i => i.Name);
        var transfers = await db.Transfers.AsNoTracking().Where(t => t.Status != TransferStatus.Rejected).ToListAsync();

        var rows = new List<RiskRow>();
        foreach (var warehouse in Warehouses.All)
        {
            var local = lines.Where(l => l.Warehouse == warehouse).ToList();
            var deliveries = purchases.Where(p => p.Warehouse == warehouse).ToList();
            var atRisk = DeliveryRisk.Find(
                local.Select(l => new OrderLine(l.OrderNo, l.ItemNo, l.Quantity, l.DueDate)),
                stock.Where(s => s.Warehouse == warehouse).ToDictionary(s => s.ItemNo, s => s.OnHand),
                deliveries.Where(p => p.ExpectedDate is not null)
                    .Select(p => new InboundLine(p.ItemNo, p.Quantity, p.ExpectedDate!.Value)).ToList());

            var other = Warehouses.All.Single(w => w != warehouse);
            foreach (var risk in atRisk)
            {
                var undated = deliveries.Where(p => p.ItemNo == risk.Line.ItemNo && p.ExpectedDate is null).ToList();
                var reason = undated.Count == 0 ? risk.Reason
                    : $"{undated.Sum(p => p.Quantity)} are on order, but {string.Join(" and ", undated.Select(p => p.Supplier).Distinct())} hasn't given a date";

                rows.Add(new RiskRow(warehouse, risk.Line.OrderNo, local.First(l => l.OrderNo == risk.Line.OrderNo).Customer,
                    risk.Line.ItemNo, names[risk.Line.ItemNo], risk.Line.Quantity, risk.Short, risk.Line.DueDate, reason, other,
                    await db.FreeAsync(risk.Line.ItemNo, other),
                    transfers.Where(t => t.ItemNo == risk.Line.ItemNo && t.To == warehouse).Sum(t => t.Quantity),
                    stock.Where(s => s.ItemNo == risk.Line.ItemNo && s.Warehouse == warehouse).Select(s => s.AsOf).SingleOrDefault()));
            }
        }

        var oldest = stock.GroupBy(s => s.Warehouse).ToDictionary(g => g.Key, g => g.Min(s => s.AsOf));
        return new Evidence<RiskReport>(
            new RiskReport(today, friday, lines.Count, rows.OrderBy(r => r.DueDate).ThenBy(r => r.OrderNo).ToList(), oldest),
            "Operations database", oldest.Values.Min());
    }
}
