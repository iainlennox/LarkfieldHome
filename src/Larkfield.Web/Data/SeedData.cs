using Microsoft.EntityFrameworkCore;

namespace Larkfield.Web.Data;

/// <summary>
/// Invented data with known answers. The demo's day is Monday 11 January 2027.
/// Orders at risk that week: SO-1002 (20 lamps, late delivery), SO-1003 (15 throws, none coming),
/// SO-1004 (10 vases, supplier gave no date) and SO-1005 (8 mirrors in Leeds, none coming).
/// </summary>
public static class SeedData
{
    public static readonly DateTimeOffset Now = new(2027, 1, 11, 9, 0, 0, TimeSpan.Zero);
    public static readonly DateOnly Today = new(2027, 1, 11);

    public static async Task AddAsync(OpsDb db)
    {
        if (await db.Items.AnyAsync()) return;

        (string No, string Name, int Glasgow, int Leeds)[] items =
        [
            ("LAMP", "Table lamp", 100, 90), ("THROW", "Wool throw", 25, 12), ("VASE", "Stoneware vase", 30, 45),
            ("MIRROR", "Round mirror", 40, 12), ("RUG", "Hallway rug", 60, 60), ("BOWL", "Serving bowl", 200, 180),
            ("CANDLE", "Beeswax candle", 500, 450), ("CLOCK", "Wall clock", 70, 55), ("BASKET", "Willow basket", 120, 90),
            ("FRAME", "Picture frame", 150, 160),
        ];
        foreach (var i in items)
        {
            db.Items.Add(new Item { ItemNo = i.No, Name = i.Name });
            db.Stock.Add(new Stock { ItemNo = i.No, Warehouse = Warehouses.Glasgow, OnHand = i.Glasgow, AsOf = Now.AddMinutes(-5) });
            // Leeds was last read ten minutes ago, except mirrors, which are deliberately a day old
            db.Stock.Add(new Stock { ItemNo = i.No, Warehouse = Warehouses.Leeds, OnHand = i.Leeds, AsOf = i.No == "MIRROR" ? Now.AddDays(-1) : Now.AddMinutes(-10) });
        }

        void Order(string no, string customer, string item, string warehouse, int quantity, int dueInDays, bool shipped = false) =>
            db.SalesLines.Add(new SalesLine { OrderNo = no, Customer = customer, ItemNo = item, Warehouse = warehouse, Quantity = quantity, DueDate = Today.AddDays(dueInDays), Shipped = shipped });

        Order("SO-1001", "Pine Street Interiors", "LAMP", Warehouses.Glasgow, 60, 2);
        Order("SO-1002", "Harbour Gifts", "LAMP", Warehouses.Glasgow, 60, 4);
        Order("SO-1003", "The Corner House", "THROW", Warehouses.Glasgow, 40, 3);
        Order("SO-1004", "Oak and Linen", "VASE", Warehouses.Glasgow, 40, 4);
        Order("SO-1005", "Pine Street Interiors", "MIRROR", Warehouses.Leeds, 20, 1);
        Order("SO-1006", "Harbour Gifts", "RUG", Warehouses.Glasgow, 90, 4);      // covered by a delivery on the 13th
        Order("SO-1007", "The Corner House", "LAMP", Warehouses.Leeds, 40, 3);
        Order("SO-1008", "Oak and Linen", "THROW", Warehouses.Glasgow, 30, 10);   // next week, so not in this week's report
        Order("SO-0990", "Harbour Gifts", "LAMP", Warehouses.Glasgow, 500, -5, shipped: true);

        string[] customers = ["Pine Street Interiors", "Harbour Gifts", "The Corner House", "Oak and Linen"];
        string[] ample = ["BOWL", "CANDLE", "CLOCK", "BASKET", "FRAME"];
        for (var n = 0; n < 30; n++)
            Order($"SO-{1100 + n}", customers[n % 4], ample[n % 5], Warehouses.All[n % 2], 3 + n % 7, n % 5);

        void Delivery(string no, string supplier, string item, int quantity, int? inDays) =>
            db.PurchaseLines.Add(new PurchaseLine { PoNo = no, Supplier = supplier, ItemNo = item, Warehouse = Warehouses.Glasgow, Quantity = quantity, ExpectedDate = inDays is { } d ? Today.AddDays(d) : null });

        Delivery("PO-501", "Brightwell Lighting", "LAMP", 200, 7);
        Delivery("PO-502", "Clyde Ceramics", "VASE", 50, null);
        Delivery("PO-503", "Northern Weave", "RUG", 50, 2);

        await db.SaveChangesAsync();
    }
}
