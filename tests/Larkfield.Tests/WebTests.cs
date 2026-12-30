using System.Net;
using Larkfield.Web.Data;
using Larkfield.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Tests;

[Collection("Photos")]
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
    public async Task Incidents_are_visible_by_role_counted_for_managers_and_closed_once()
    {
        var manager = await app.SignedInAs("manager");
        var planner = await app.SignedInAs("planner");

        // Before anything is filed, the manager's count reads zero and is shown anyway.
        Assert.Contains("0 open incidents", await manager.GetStringAsync("/incidents"));
        Assert.Contains("0 open incidents", await manager.GetStringAsync("/"));

        // Two incidents, filed directly through the service: one per warehouse.
        var leedsId = await FileIncident(Warehouses.Leeds, "Priya Shah");
        var glasgowId = await FileIncident(Warehouses.Glasgow, "Euan Kerr");

        // Glasgow only sees its own incident, and the Leeds incident's address is refused.
        var glasgow = await app.SignedInAs("glasgow");
        var listForGlasgow = await glasgow.GetStringAsync("/incidents");
        Assert.Contains(Warehouses.Glasgow, listForGlasgow);
        Assert.DoesNotContain(Warehouses.Leeds, listForGlasgow);
        var refused = await glasgow.GetAsync($"/incidents/{leedsId}");
        Assert.True((refused.Headers.Location?.PathAndQuery?.StartsWith("/denied") ?? false)
            || refused.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);

        // Planners see both warehouses but change nothing and file nothing.
        var pageForPlanner = await planner.GetStringAsync("/incidents");
        Assert.Contains(Warehouses.Leeds, pageForPlanner);
        Assert.Contains(Warehouses.Glasgow, pageForPlanner);
        Assert.DoesNotContain("Close incident", pageForPlanner);
        Assert.Equal(2, (await app.With<OpsDb, List<QualityIncident>>(d => d.Incidents.ToListAsync())).Count);

        // The manager's count reads exactly right while both are open.
        Assert.Contains("2 open incidents", await manager.GetStringAsync("/incidents"));
        Assert.Contains("2 open incidents", await manager.GetStringAsync("/"));

        // Closing shows who closed it and when, from the demo clock; closing twice complains.
        await TestApp.Post(manager, $"/incidents/{glasgowId}", $"/incidents/{glasgowId}/close", new());
        var closedPage = await manager.GetStringAsync($"/incidents/{glasgowId}");
        Assert.Contains("Tom Reid", closedPage);
        Assert.Contains(SeedData.Now.ToString("d MMM yyyy"), closedPage);
        Assert.Contains("1 open incident", await manager.GetStringAsync("/incidents"));   // singular wording
        await TestApp.Post(manager, $"/incidents/{glasgowId}", $"/incidents/{glasgowId}/close", new());
        Assert.Contains("That incident has already been dealt with.", await manager.GetStringAsync($"/incidents/{glasgowId}"));

        // Nobody gets an edit route: no /incidents/.../edit exists for managers or planners.
        foreach (var person in new[] { manager, planner })
            Assert.Equal(HttpStatusCode.NotFound, (await person.GetAsync($"/incidents/{glasgowId}/edit")).StatusCode);

        // Nor a form on the planner's incident page beyond the layout's own sign-out form.
        var plannerPage = (await planner.GetStringAsync($"/incidents/{glasgowId}"))
            .Replace("<form method=\"post\" action=\"/sign-out\"", "<formX")
            .Replace("<form", string.Empty);
        Assert.DoesNotContain("formX method=\"post\" action=\"/transfers", plannerPage);
        Assert.DoesNotContain("/edit", await manager.GetStringAsync($"/incidents/{glasgowId}"));   // no edit route in any link, either
        Assert.Contains("<h1>", plannerPage);   // sanity: it really is the incident's page
    }

    Task<Guid> FileIncident(string warehouse, string user) => app.With<QualityIncidentService, Guid>(async s =>
    {
        Assert.Null(await s.FileAsync("LAMP", warehouse, 3, "Dropped in transit",
            "The shade was cracked when it fell off the shelf.", ["photos/lamp-1.jpg"], user));
        return (await app.With<OpsDb, QualityIncident>(d => d.Incidents.SingleAsync(i => i.Warehouse == warehouse))).Id;
    });

    [Fact]
    public async Task A_refused_request_explains_why_and_keeps_the_form()
    {
        var planner = await app.SignedInAs("planner");
        var html = await (await TestApp.Post(planner, "/transfers/new", "/transfers/new", new() { ["ItemNo"] = "LAMP", ["From"] = "Leeds", ["To"] = "Glasgow", ["Quantity"] = "999" })).Content.ReadAsStringAsync();
        Assert.Contains("only 50 free", html);
        Assert.Contains("value=\"999\"", html);
    }
}
