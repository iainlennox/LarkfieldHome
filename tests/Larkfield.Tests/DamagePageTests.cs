using System.Net;
using System.Text.RegularExpressions;
using Larkfield.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Tests;

[Collection("Photos")]   // photographs are real files in a shared folder wiped at each start: one class at a time
public class DamagePageTests : IDisposable
{
    readonly TestApp app = new();
    public void Dispose() => app.Dispose();

    static byte[] Jpeg(int size = 64) => [0xFF, 0xD8, 0xFF, .. Enumerable.Repeat((byte)0x42, size - 3), 0xFF, 0xD9];
    static byte[] Png() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    static Dictionary<string, string> Typed(string description = "The shade was cracked when it fell off the shelf.") =>
        new() { ["itemNo"] = "LAMP", ["quantity"] = "3", ["reason"] = "Dropped in transit", ["description"] = description };

    [Fact]
    public async Task The_upload_form_is_multipart_so_a_browser_actually_sends_the_photographs()
    {
        var leeds = await app.SignedInAs("leeds");
        var page = await leeds.GetStringAsync("/damage");

        // A form with a file input posts nothing unless its enctype is multipart/form-data:
        // without it a browser drops every chosen photograph before sending. Requests made directly
        // to /damage/upload never showed this, so the page itself is what's checked here.
        var uploadForm = Regex.Match(page, "<form[^>]*action=\"/damage\"[^>]*>").Value;   // just the opening tag
        Assert.Contains("enctype=\"multipart/form-data\"", uploadForm);
        Assert.Contains("<input name=\"photos\" type=\"file\"", page);
        // Every button of the one form names its action in a hidden field: a browser needs no other cue.
        foreach (var verb in new[] { "upload", "submit" })
            Assert.Matches(new Regex($"name=\"action\" value=\"{verb}\">\\s*<button[^>]*>(Upload photographs|Submit incident)</button>", RegexOptions.Singleline), page);
        Assert.DoesNotContain("formaction", page);   // no button relies on an attribute browsers may drop
    }

    [Fact]
    public async Task The_form_offers_no_warehouse_and_a_posted_one_is_ignored()
    {
        var leeds = await app.SignedInAs("leeds");

        // No warehouse choice anywhere on the form.
        var page = await leeds.GetStringAsync("/damage");
        Assert.DoesNotContain("warehouse", page.ToLowerInvariant());

        // A posted form naming the other warehouse is ignored entirely: the report files for the worker's own warehouse.
        var fields = Typed();
        fields["warehouse"] = Warehouses.Glasgow;   // an injected field a tampered or confused form might carry
        await TestApp.PostMultipart(leeds, "/damage", "/damage", fields, [("photo1", "jpg", Jpeg()), ("photo2", "png", Png())], action: "upload");
        var submitted = await TestApp.PostMultipart(leeds, "/damage", "/damage", new Dictionary<string, string>(fields), null, action: "submit");
        Assert.StartsWith("/incidents/", submitted.Headers.Location!.OriginalString);

        var incident = await app.With<OpsDb, QualityIncident>(d => d.Incidents.SingleAsync());
        Assert.Equal(Warehouses.Leeds, incident.Warehouse);   // from the sign-in claim, never the form
    }

    [Fact]
    public async Task An_unfinished_report_survives_leaving_the_page()
    {
        var leeds = await app.SignedInAs("leeds");

        // Type a report, leave and come back: everything is still there. The form offers no warehouse choice.
        await TestApp.PostMultipart(leeds, "/damage", "/damage", Typed(),
            [("photo1", "jpg", Jpeg()), ("photo2", "png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])]);
        Assert.DoesNotContain("<select name=\"From\"", await leeds.GetStringAsync("/damage"));

        var again = await app.SignedInAs("leeds");   // a brand-new client session; the draft lives on the server
        var page = await again.GetStringAsync("/damage");
        Assert.Contains("The shade was cracked when it fell off the shelf.", page);
        Assert.Contains("Dropped in transit", page);
        Assert.Contains("value=\"3\"", page);
        Assert.Equal(2, Count(page, "<img"));
        Assert.Contains("selected=\"selected\"", page);   // the item select kept LAMP
    }

    [Fact]
    public async Task Submitting_files_an_open_incident_and_leads_to_its_page()
    {
        var leeds = await app.SignedInAs("leeds");
        // Nothing is filed until the explicit submit: first the photographs are attached, then the worker submits.
        var uploaded = await TestApp.PostMultipart(leeds, "/damage", "/damage", Typed(), [("photo1", "jpg", Jpeg()), ("photo2", "png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])]);
        Assert.Equal(HttpStatusCode.Redirect, uploaded.StatusCode);
        var submitted = await TestApp.PostMultipart(leeds, "/damage", "/damage", Typed());
        Assert.NotNull(submitted.Headers.Location);
        Assert.StartsWith("/incidents/", submitted.Headers.Location!.OriginalString);   // relative Location: compare the raw string
        var id = await app.With<OpsDb, Guid>(d => d.Incidents.Select(i => i.Id).SingleAsync());
        Assert.Equal($"/incidents/{id}", submitted.Headers.Location!.OriginalString);

        var incident = await app.With<OpsDb, QualityIncident>(d => d.Incidents.SingleAsync());
        Assert.Equal(IncidentStatus.Open, incident.Status);
        Assert.Equal("Priya Shah", incident.ReportedBy);                       // filed by Priya Shah
        Assert.Equal(SeedData.Now.UtcDateTime, incident.ReportedAt);           // dated 11 January 2027
        Assert.Equal(Warehouses.Leeds, incident.Warehouse);                    // warehouse Leeds, from the claim

        // It appears in their /incidents list, and the record shows its photographs as <img> elements.
        var list = await leeds.GetStringAsync("/incidents");
        Assert.Contains($"/incidents/{id}", list);
        var detail = await leeds.GetStringAsync($"/incidents/{id}");
        Assert.Equal(2, Count(detail, "<img"));
        Assert.Contains("Priya Shah", detail);

        // The draft is gone: nothing was filed until the explicit submit, and submitting clears it.
        var fresh = await leeds.GetStringAsync("/damage");
        Assert.DoesNotContain("The shade was cracked", fresh);
        Assert.DoesNotContain("<img", fresh);
    }

    [Fact]
    public async Task Discarding_removes_the_unfinished_report()
    {
        var leeds = await app.SignedInAs("leeds");
        await TestApp.PostMultipart(leeds, "/damage", "/damage", Typed(), [("photo1", "jpg", Jpeg())]);
        await TestApp.Post(leeds, "/damage", "/damage/discard", new());

        var fresh = await leeds.GetStringAsync("/damage");
        Assert.DoesNotContain("Dropped in transit", fresh);
        Assert.DoesNotContain("<img", fresh);
        Assert.Empty(await app.With<OpsDb, List<QualityIncident>>(d => d.Incidents.ToListAsync()));
    }

    [Fact]
    public async Task Removing_a_photograph_keeps_everything_typed()
    {
        var leeds = await app.SignedInAs("leeds");
        await TestApp.PostMultipart(leeds, "/damage", "/damage", Typed(), [("photo1", "jpg", Jpeg())]);

        var removed = await TestApp.PostMultipart(leeds, "/damage", "/damage", Typed(), null, removeIndex: 0);
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        var page = await leeds.GetStringAsync(removed.Headers.Location!);
        Assert.DoesNotContain("<img", page);
        Assert.Contains("The shade was cracked when it fell off the shelf.", page);
        Assert.Contains("Dropped in transit", page);
    }

    [Fact]
    public async Task Planners_and_managers_are_sent_to_denied()
    {
        foreach (var persona in new[] { "planner", "manager" })
        {
            var person = await app.SignedInAs(persona);
            Assert.Contains("/denied", (await person.GetAsync("/damage")).Headers.Location!.OriginalString);
        }
    }

    [Fact]
    public async Task Posting_without_a_description_returns_the_form_with_a_problem_and_files_nothing()
    {
        var leeds = await app.SignedInAs("leeds");
        var refused = await TestApp.PostMultipart(leeds, "/damage", "/damage",
            new() { ["itemNo"] = "LAMP", ["quantity"] = "3", ["reason"] = "Dropped in transit", ["description"] = "" },
            [("photo1", "jpg", Jpeg())], action: "upload");   // attach the photograph first, exactly as the upload button does
        var submitted = await TestApp.PostMultipart(leeds, "/damage", "/damage",
            new() { ["itemNo"] = "LAMP", ["quantity"] = "3", ["reason"] = "Dropped in transit", ["description"] = "" });

        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        var html = await submitted.Content.ReadAsStringAsync();
        Assert.Contains("role=\"alert\"", html);
        Assert.Empty(await app.With<OpsDb, List<QualityIncident>>(d => d.Incidents.ToListAsync()));
    }

    [Fact]
    public async Task The_tasks_page_links_damaged_stock()
    {
        var leeds = await app.SignedInAs("leeds");
        Assert.Contains("Damaged stock", await leeds.GetStringAsync("/tasks"));
    }

    async Task<HttpClient> ReSignIn() => await app.SignedInAs("leeds");

    static int Count(string html, string needle) => html.Split(needle).Length - 1;
}
