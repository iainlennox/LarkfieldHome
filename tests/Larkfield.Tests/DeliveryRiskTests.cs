using Larkfield.Web.Domain;

namespace Larkfield.Tests;

public class DeliveryRiskTests
{
    static readonly DateOnly Friday = new(2027, 1, 15);

    [Fact]
    public void Stock_goes_to_the_earliest_due_date_first()
    {
        var orders = new[]
        {
            new OrderLine("SO-2", "LAMP", 60, Friday),
            new OrderLine("SO-1", "LAMP", 60, Friday.AddDays(-2)),
        };
        var stock = new Dictionary<string, int> { ["LAMP"] = 100 };
        var inbound = new[] { new InboundLine("LAMP", 200, Friday.AddDays(3)) };

        var risk = Assert.Single(DeliveryRisk.Find(orders, stock, inbound));

        Assert.Equal("SO-2", risk.Line.OrderNo);
        Assert.Equal(20, risk.Short);
        Assert.Equal("More stock is due, but after the delivery date", risk.Reason);
    }

    [Fact]
    public void A_delivery_on_the_due_date_counts() =>
        Assert.Empty(DeliveryRisk.Find([new("SO-1", "RUG", 10, Friday)], new Dictionary<string, int>(), [new("RUG", 10, Friday)]));

    [Fact]
    public void With_nothing_on_the_way_the_whole_line_is_short()
    {
        var risk = Assert.Single(DeliveryRisk.Find([new("SO-1", "RUG", 10, Friday)], new Dictionary<string, int>(), []));
        Assert.Equal(10, risk.Short);
        Assert.Equal("Not enough stock, and none on the way", risk.Reason);
    }
}
