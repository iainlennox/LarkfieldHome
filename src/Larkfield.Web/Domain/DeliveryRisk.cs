namespace Larkfield.Web.Domain;

public record OrderLine(string OrderNo, string ItemNo, int Quantity, DateOnly DueDate);
public record InboundLine(string ItemNo, int Quantity, DateOnly ExpectedDate);
public record LineAtRisk(OrderLine Line, int Short, string Reason);

/// <summary>Finds order lines that can't be fulfilled in time. It works on one warehouse's orders, stock and deliveries.</summary>
public static class DeliveryRisk
{
    public static List<LineAtRisk> Find(
        IEnumerable<OrderLine> orders,
        IReadOnlyDictionary<string, int> stockOnHand,
        IReadOnlyCollection<InboundLine> inbound)
    {
        var atRisk = new List<LineAtRisk>();

        foreach (var item in orders.GroupBy(o => o.ItemNo))
        {
            var deliveries = inbound.Where(i => i.ItemNo == item.Key).ToList();
            var allocated = 0;

            // Stock goes to the earliest due date first
            foreach (var line in item.OrderBy(o => o.DueDate).ThenBy(o => o.OrderNo))
            {
                var available = stockOnHand.GetValueOrDefault(item.Key)
                    + deliveries.Where(d => d.ExpectedDate <= line.DueDate).Sum(d => d.Quantity)
                    - allocated;
                var shortBy = Math.Max(0, line.Quantity - available);
                allocated += line.Quantity - shortBy;

                if (shortBy > 0)
                    atRisk.Add(new LineAtRisk(line, shortBy,
                        deliveries.Any(d => d.ExpectedDate > line.DueDate)
                            ? "More stock is due, but after the delivery date"
                            : "Not enough stock, and none on the way"));
            }
        }

        return atRisk;
    }
}
