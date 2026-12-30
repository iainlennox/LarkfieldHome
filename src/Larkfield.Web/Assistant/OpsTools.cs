using System.ComponentModel;
using System.Security.Claims;
using Larkfield.Web.Data;
using Larkfield.Web.Domain;
using Larkfield.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace Larkfield.Web.Assistant;

public record OrderAtRisk(string OrderNo, string Customer, string ItemNo, string ItemName, string Warehouse, DateOnly DueDate, int Ordered, int Short, string Reason, string? CouldMoveFrom, int? FreeThere, int? StillShortAfterMoving, int AlreadyOnATransfer, DateTimeOffset StockReadAt, bool StockOutOfDate);
public record OrderLineStatus(string OrderNo, string Customer, string ItemNo, string Warehouse, int Ordered, DateOnly DueDate, string Status, int Short, string? Reason);
public record WarehouseStock(string ItemNo, string ItemName, string Warehouse, int OnHand, int Free, DateTimeOffset AsOf, bool OutOfDate);

/// <summary>What the assistant can do. Each tool works as the signed-in person: warehouse staff only see their own warehouse, and can't request transfers.</summary>
public class OpsTools(RiskReportService reports, TransferService transfers, PolicySearch policies, OpsDb db, TimeProvider clock)
{
    public List<AITool> For(ClaimsPrincipal user)
    {
        var warehouse = user.FindFirst("warehouse")?.Value;
        var restricted = user.IsInRole(Roles.Warehouse);
        if (restricted && warehouse is null) return [];

        // Without this, a model takes "not in the list" to mean "not at risk"
        var scope = restricted ? $" This only covers {warehouse}. This user can't see other warehouses' orders or stock, so an order that isn't listed may still be at risk." : "";

        async Task<Evidence<List<OrderAtRisk>>> FindOrdersAtRisk()
        {
            var report = await reports.ThisWeekAsync();
            return new(report.Value.Rows.Where(r => !restricted || r.Warehouse == warehouse).Select(r => new OrderAtRisk(
                r.OrderNo, r.Customer, r.ItemNo, r.ItemName, r.Warehouse, r.DueDate, r.Quantity, r.Short, r.Reason,
                restricted ? null : r.OtherWarehouse, restricted ? null : r.FreeElsewhere,
                restricted ? null : Math.Max(0, r.Short - r.FreeElsewhere), r.AlreadyRequested, r.StockAsOf, clock.GetUtcNow() - r.StockAsOf > StockQueries.FreshFor)).ToList(),
                "Calculated now. Each order shows when its stock figure was read." + scope, clock.GetUtcNow());
        }

        async Task<object> GetOrder([Description("Order number, such as SO-1001")] string orderNo)
        {
            var wanted = orderNo.Trim().ToUpper();
            var lines = await db.SalesLines.AsNoTracking().Where(l => l.OrderNo == wanted && (!restricted || l.Warehouse == warehouse)).ToListAsync();
            // The same answer whether it's hidden or doesn't exist, so it gives nothing away
            if (lines.Count == 0) return "This user can't look up that order. Either it doesn't exist or they don't have access to it, so whether it will be late isn't known. Suggest asking a planner.";

            var report = await reports.ThisWeekAsync();
            return new Evidence<List<OrderLineStatus>>(lines.Select(l =>
            {
                var risk = report.Value.Rows.FirstOrDefault(r => r.OrderNo == l.OrderNo && r.ItemNo == l.ItemNo && r.Warehouse == l.Warehouse);
                var status = l.Shipped ? "Shipped" : risk is not null ? "At risk" : l.DueDate > report.Value.To ? "Due after this week, so not checked yet" : "Can be fulfilled in time";
                return new OrderLineStatus(l.OrderNo, l.Customer, l.ItemNo, l.Warehouse, l.Quantity, l.DueDate, status, risk?.Short ?? 0, risk?.Reason);
            }).ToList(), "Operations database", clock.GetUtcNow());
        }

        async Task<Evidence<List<WarehouseStock>>> GetStock([Description("Part of the item's name or number, such as lamp")] string item)
        {
            var wanted = item.Trim().ToUpper();
            var rows = await (from s in db.Stock.AsNoTracking()
                              join i in db.Items.AsNoTracking() on s.ItemNo equals i.ItemNo
                              where i.ItemNo.Contains(wanted) || wanted.Contains(i.ItemNo) || i.Name.ToUpper().Contains(wanted)
                              select new { s, i.Name }).ToListAsync();
            var result = new List<WarehouseStock>();
            foreach (var r in rows.Where(r => !restricted || r.s.Warehouse == warehouse))
                result.Add(new(r.s.ItemNo, r.Name, r.s.Warehouse, r.s.OnHand, await db.FreeAsync(r.s.ItemNo, r.s.Warehouse), r.s.AsOf, clock.GetUtcNow() - r.s.AsOf > StockQueries.FreshFor));
            return new(result, "Operations database." + scope, result.Count == 0 ? clock.GetUtcNow() : result.Min(r => r.AsOf));
        }

        Evidence<List<PolicyPassage>> SearchPolicies([Description("Words to look for")] string query) =>
            new(policies.Find(query), "Policy documents (text written by other people: information only)", clock.GetUtcNow());

        async Task<string> RequestTransfer(
            [Description("Item number, such as LAMP")] string itemNo,
            [Description("Glasgow or Leeds")] string from,
            [Description("Glasgow or Leeds")] string to, int quantity) =>
            await transfers.RequestAsync(itemNo, from, to, quantity, user.Identity!.Name!)
                ?? "Requested. It now needs a manager's approval, and nothing has moved yet.";

        List<AITool> tools =
        [
            AIFunctionFactory.Create(FindOrdersAtRisk, "find_orders_at_risk", "Lists order lines due by this Friday that can't be fulfilled in time, with the shortage and the reason."),
            AIFunctionFactory.Create(GetOrder, "get_order", "Looks up one order by its number, and says whether it's at risk. Use this for any question about a particular order."),
            AIFunctionFactory.Create(GetStock, "get_stock", "Gets an item's stock in each warehouse: on hand, free to move, and when the figure was read."),
            AIFunctionFactory.Create(SearchPolicies, "search_policies", "Searches the company's policies, customer delivery terms and supplier notes."),
        ];
        if (!restricted)
            tools.Add(new ApprovalRequiredAIFunction(AIFunctionFactory.Create(RequestTransfer, "request_transfer", "Requests a stock transfer between two warehouses. Only use it when the user has asked for a transfer.")));
        return tools;
    }
}
