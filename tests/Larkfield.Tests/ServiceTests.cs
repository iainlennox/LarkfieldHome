using Larkfield.Web.Data;
using Larkfield.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Tests;

[Collection("Photos")]
public class ServiceTests : IDisposable
{
    readonly TestApp app = new();
    public void Dispose() => app.Dispose();

    Task<string?> Request(int quantity, string item = "LAMP", string from = "Leeds", string to = "Glasgow") =>
        app.With<TransferService, string?>(s => s.RequestAsync(item, from, to, quantity, "Ailsa Grant"));
    Task<string?> Approve(Guid id, bool allowed = true) => app.With<TransferService, string?>(s => s.ApproveAsync(id, "Tom Reid", allowed));
    Task<List<Transfer>> Transfers() => app.With<OpsDb, List<Transfer>>(d => d.Transfers.ToListAsync());
    Task<int> Outbox() => app.With<OpsDb, int>(d => d.Outbox.CountAsync());

    [Fact]
    public async Task The_report_finds_the_four_orders_planted_in_the_data()
    {
        var report = (await app.With<RiskReportService, Web.Domain.Evidence<RiskReport>>(s => s.ThisWeekAsync())).Value;

        Assert.Equal(37, report.OpenLines);
        Assert.Equal([("SO-1005", 8, 40), ("SO-1003", 15, 12), ("SO-1002", 20, 50), ("SO-1004", 10, 45)],
            report.Rows.Select(r => (r.OrderNo, r.Short, r.FreeElsewhere)));
        Assert.Equal("50 are on order, but Clyde Ceramics hasn't given a date", report.Rows.Single(r => r.OrderNo == "SO-1004").Reason);
    }

    [Theory]
    [InlineData(0, "LAMP", "Leeds", "Glasgow", "more than zero")]
    [InlineData(5, "LAMP", "Leeds", "Leeds", "two different")]
    [InlineData(5, "LAMP", "Paris", "Leeds", "one of our")]
    [InlineData(5, "GHOST", "Leeds", "Glasgow", "doesn't exist")]
    [InlineData(51, "LAMP", "Leeds", "Glasgow", "only 50 free")]
    [InlineData(1, "MIRROR", "Leeds", "Glasgow", "out of date")]
    public async Task Bad_requests_are_refused(int quantity, string item, string from, string to, string problem)
    {
        Assert.Contains(problem, await Request(quantity, item, from, to));
        Assert.Empty(await Transfers());
    }

    [Fact]
    public async Task Only_somebody_with_permission_can_approve()
    {
        await Request(20);
        var id = (await Transfers()).Single().Id;
        Assert.Contains("permission", await Approve(id, allowed: false));
        Assert.Equal(0, await Outbox());
        Assert.Null(await Approve(id));
        Assert.Contains("already", await Approve(id));
        Assert.Equal(1, await Outbox());
    }

    [Fact]
    public async Task Stock_is_checked_again_when_approving()
    {
        await Request(20);
        await app.With<OpsDb, int>(d => d.Stock.Where(s => s.ItemNo == "LAMP" && s.Warehouse == "Leeds").ExecuteUpdateAsync(x => x.SetProperty(s => s.OnHand, 45)));
        Assert.Contains("only 5 free", await Approve((await Transfers()).Single().Id));
        Assert.Equal(0, await Outbox());
    }

    [Fact]
    public async Task Old_stock_figures_block_an_approval()
    {
        await Request(20);
        app.Clock.Now += TimeSpan.FromHours(2);
        Assert.Contains("out of date", await Approve((await Transfers()).Single().Id));
    }

    [Fact]
    public async Task Two_transfers_cannot_both_use_the_same_free_stock()
    {
        await Request(30);
        await Request(30);
        var results = await Task.WhenAll((await Transfers()).Select(t => Task.Run(() => Approve(t.Id))));
        Assert.Single(results, r => r is null);
        Assert.Single(results, r => r?.Contains("only 20 free") == true);
        Assert.Equal(1, await Outbox());
    }

    [Fact]
    public async Task A_message_delivered_twice_makes_one_task()
    {
        var message = new StockCheckRequested(Guid.NewGuid(), "LAMP", "Leeds", 20);
        for (var i = 0; i < 2; i++) await app.With<StockCheckHandler, int>(async h => { await h.HandleAsync(message); return 0; });
        Assert.Equal(1, await app.With<OpsDb, int>(d => d.Tasks.CountAsync()));
    }

    [Fact]
    public async Task A_message_that_keeps_failing_stops_after_ten_attempts()
    {
        await app.With<OpsDb, int>(d => { d.Outbox.Add(new OutboxMessage { Id = Guid.NewGuid(), Type = "Unknown" }); return d.SaveChangesAsync(); });
        for (var i = 0; i < 12; i++) await app.DispatchAsync();
        var message = await app.With<OpsDb, OutboxMessage>(d => d.Outbox.SingleAsync());
        Assert.Equal(10, message.Attempts);
        Assert.Null(message.SentAt);
        Assert.Contains("No handler", message.LastError);
    }
}
