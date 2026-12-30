using System.ComponentModel;
using System.Security.Claims;
using Larkfield.Web.Data;
using Larkfield.Web.Domain;
using Larkfield.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace Larkfield.Web.Assistant;

public record OrderAtRisk(string OrderNo, string Customer, string ItemNo, string ItemName, string Warehouse, DateOnly DueDate, int Ordered, int Short, string Reason, string? CouldMoveFrom, int? FreeThere, int AlreadyOnATransfer);
public record WarehouseStock(string ItemNo, string ItemName, string Warehouse, int OnHand, int Free, DateTimeOffset AsOf, bool OutOfDate);

/// <summary>What the assistant can do. Each tool works as the signed-in person: warehouse staff only see their own warehouse, and can't request transfers.</summary>
public class OpsTools(RiskReportService reports, TransferService transfers, PolicySearch policies, OpsDb db, TimeProvider clock)
{
    public List<AITool> For(ClaimsPrincipal user)
    {
        var warehouse = user.FindFirst("warehouse")?.Value;
        var restricted = user.IsInRole(Roles.Warehouse);
        if (restricted && warehouse is null) return [];

        async Task<Evidence<List<OrderAtRisk>>> FindOrdersAtRisk()
        {
            var report = await reports.ThisWeekAsync();
            return new(report.Value.Rows.Where(r => !restricted || r.Warehouse == warehouse).Select(r => new OrderAtRisk(
                r.OrderNo, r.Customer, r.ItemNo, r.ItemName, r.Warehouse, r.DueDate, r.Quantity, r.Short, r.Reason,
                restricted ? null : r.OtherWarehouse, restricted ? null : r.FreeElsewhere, r.AlreadyRequested)).ToList(), report.Source, report.AsOf);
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
            return new(result, "Operations database", result.Count == 0 ? clock.GetUtcNow() : result.Min(r => r.AsOf));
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
            AIFunctionFactory.Create(GetStock, "get_stock", "Gets an item's stock in each warehouse: on hand, free to move, and when the figure was read."),
            AIFunctionFactory.Create(SearchPolicies, "search_policies", "Searches the company's policies, customer delivery terms and supplier notes."),
        ];
        if (!restricted)
            tools.Add(new ApprovalRequiredAIFunction(AIFunctionFactory.Create(RequestTransfer, "request_transfer", "Requests a stock transfer between two warehouses. Only use it when the user has asked for a transfer.")));
        return tools;
    }
}
