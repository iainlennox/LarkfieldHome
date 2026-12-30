using System.Net;
using Larkfield.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Tests;

public class WebTests : IDisposable
{
    readonly TestApp app = new();
    public void Dispose() => app.Dispose();

    [Fact]
    public async Task A_transfer_goes_from_the_report_to_a_confirmed_count()
    {
        var planner = await app.SignedInAs("planner");
        Assert.Contains("Move 20 from Leeds", await planner.GetStringAsync("/"));
        var form = "/transfers/new?itemNo=LAMP&from=Leeds&to=Glasgow&quantity=20";
        await TestApp.Post(planner, form, "/transfers/new", new() { ["ItemNo"] = "LAMP", ["From"] = "Leeds", ["To"] = "Glasgow", ["Quantity"] = "20" });
        var id = await app.With<OpsDb, Guid>(d => d.Transfers.Select(t => t.Id).SingleAsync());

        // The planner sees no button, and posting to the address directly doesn't work either
        Assert.DoesNotContain("Approve", await planner.GetStringAsync("/transfers"));
        await TestApp.Post(planner, form, $"/transfers/{id}/approve", new());
        Assert.Contains("permission", await planner.GetStringAsync("/transfers"));

        var manager = await app.SignedInAs("manager");
        await TestApp.Post(manager, "/transfers", $"/transfers/{id}/approve", new());
        await app.DispatchAsync();

        var glasgow = await app.SignedInAs("glasgow");
        Assert.Contains("Nothing to check", await glasgow.GetStringAsync("/tasks"));
        await TestApp.Post(glasgow, "/tasks", $"/tasks/{id}/complete", new() { ["counted"] = "20" });
        Assert.Contains("another warehouse", await glasgow.GetStringAsync("/tasks"));

        var leeds = await app.SignedInAs("leeds");
        await TestApp.Post(leeds, "/tasks", $"/tasks/{id}/complete", new() { ["counted"] = "20" });
        Assert.Contains("Confirmed", await manager.GetStringAsync("/transfers"));
        Assert.Equal(["Requested", "Approved", "Counted 20"], await app.With<OpsDb, List<string>>(d => d.Audit.OrderBy(a => a.Id).Select(a => a.Action).ToListAsync()));
    }

    [Fact]
    public async Task Pages_need_the_right_person()
    {
        var anonymous = app.CreateClient(new() { AllowAutoRedirect = false });
        foreach (var page in new[] { "/", "/transfers", "/tasks" })
            Assert.StartsWith("/sign-in", (await anonymous.GetAsync(page)).Headers.Location!.PathAndQuery);

        var leeds = await app.SignedInAs("leeds");
        Assert.StartsWith("/denied", (await leeds.GetAsync("/transfers")).Headers.Location!.PathAndQuery);
        var planner = await app.SignedInAs("planner");
        Assert.StartsWith("/denied", (await planner.GetAsync("/tasks")).Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Forms_without_an_antiforgery_token_are_refused() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await (await app.SignedInAs("manager")).PostAsync("/stock/refresh", null)).StatusCode);

    [Fact]
    public async Task A_refused_request_explains_why_and_keeps_the_form()
    {
        var planner = await app.SignedInAs("planner");
        var html = await (await TestApp.Post(planner, "/transfers/new", "/transfers/new", new() { ["ItemNo"] = "LAMP", ["From"] = "Leeds", ["To"] = "Glasgow", ["Quantity"] = "999" })).Content.ReadAsStringAsync();
        Assert.Contains("only 50 free", html);
        Assert.Contains("value=\"999\"", html);
    }
}
