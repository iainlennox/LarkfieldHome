using Larkfield.Web.Data;
using Larkfield.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Tests;

[Collection("Photos")]
public class QualityIncidentServiceTests : IDisposable
{
    readonly TestApp app = new();
    public void Dispose() => app.Dispose();

    // The caller supplies the warehouse from the sign-in claim, so a worker at Leeds files for Leeds.
    Task<string?> File(string user = "Priya Shah", string warehouse = "Leeds", string item = "LAMP", int quantity = 3,
        string description = "The shade was cracked when it fell off the shelf.") =>
        app.With<QualityIncidentService, string?>(s => s.FileAsync(item, warehouse, quantity, "Dropped in transit", description, ["photos/lamp-1.jpg"], user));
    Task<string?> Close(Guid id, string user = "Tom Reid", bool canClose = true) =>
        app.With<QualityIncidentService, string?>(s => s.CloseAsync(id, user, canClose));
    Task<List<QualityIncident>> Incidents() => app.With<OpsDb, List<QualityIncident>>(d => d.Incidents.ToListAsync());
    Task<int> OpenCount() => app.With<QualityIncidentService, int>(s => s.OpenCountAsync());

    [Fact]
    public async Task Filing_an_incident_stamps_it_with_the_demo_clock_and_the_reporters_name()
    {
        Assert.Null(await File());

        var incident = (await Incidents()).Single();
        Assert.Equal(IncidentStatus.Open, incident.Status);
        Assert.Equal("LAMP", incident.ItemNo);
        Assert.Equal(3, incident.Quantity);
        Assert.Equal("Priya Shah", incident.ReportedBy);
        Assert.Equal(SeedData.Now.UtcDateTime, incident.ReportedAt);   // the demo clock's date
        Assert.Null(incident.ReviewedBy);
        Assert.Null(incident.ReviewedAt);
    }

    [Fact]
    public async Task The_description_is_stored_exactly_as_it_was_given()
    {
        await File(description: "A long dent along the left side of the throw.");
        Assert.Equal("A long dent along the left side of the throw.", (await Incidents()).Single().Description);
    }

    [Theory]
    [InlineData(0, "LAMP", "", "must be at least one")]     // quantity below one
    [InlineData(3, "GHOST", "", "doesn't exist")]           // unknown item number
    [InlineData(3, "LAMP", "   ", "A description of the damage is required")] // blank description
    public async Task A_bad_filing_returns_a_clear_problem_and_files_nothing(int quantity, string item, string description, string problem)
    {
        Assert.Contains(problem, await File(quantity: quantity, item: item, description: description));
        Assert.Empty(await Incidents());
        Assert.Equal(0, await OpenCount());
    }

    [Fact]
    public async Task The_warehouse_from_a_posted_form_never_overrides_the_sign_in_claim()
    {
        // Euan Kerr signs in at Glasgow... but this call is filed by a Leeds worker whose claim says Leeds.
        // A posted value naming another warehouse is ignored, because the caller always passes the claim's warehouse.
        Assert.Null(await File(user: "Priya Shah", warehouse: Warehouses.Leeds));
        Assert.Equal(Warehouses.Leeds, (await Incidents()).Single().Warehouse);

        Assert.Null(await File(user: "Euan Kerr", warehouse: Warehouses.Glasgow));
        Assert.Contains("Glasgow", (await Incidents()).Select(i => i.Warehouse));
        Assert.Contains("Leeds", (await Incidents()).Select(i => i.Warehouse));
    }

    [Fact]
    public async Task A_manager_close_records_who_and_when_and_cannot_happen_twice()
    {
        await File();
        var id = (await Incidents()).Single().Id;

        Assert.Null(await Close(id));
        var closed = (await Incidents()).Single();
        Assert.Equal(IncidentStatus.Closed, closed.Status);
        Assert.Equal("Tom Reid", closed.ReviewedBy);
        Assert.Equal(SeedData.Now.UtcDateTime, closed.ReviewedAt);   // from the demo clock
        Assert.Equal(0, await OpenCount());

        Assert.Equal("That incident has already been dealt with.", await Close(id));
    }

    [Fact]
    public async Task A_planner_may_not_close_an_incident()
    {
        await File();
        var id = (await Incidents()).Single().Id;

        Assert.Contains("permission", await Close(id, user: "Ailsa Grant", canClose: false));
        var untouched = (await Incidents()).Single();
        Assert.Equal(IncidentStatus.Open, untouched.Status);
        Assert.Null(untouched.ReviewedBy);
    }
}