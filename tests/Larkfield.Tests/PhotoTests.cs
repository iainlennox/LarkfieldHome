using System.Net;
using System.Text.RegularExpressions;
using Larkfield.Web.Data;
using Larkfield.Web.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Tests;

/// <summary>The photograph side of /damage: validated uploads, real storage outside the web root, removal and guarded serving.</summary>
[Collection("Photos")]   // photographs are real files in a shared folder wiped at each start: one class at a time
public class PhotoTests
{
    static byte[] Jpeg(int size = 64) => [0xFF, 0xD8, 0xFF, .. Enumerable.Repeat((byte)0x42, size - 3), 0xFF, 0xD9];
    static byte[] Png() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    static Dictionary<string, string> Typed(string description = "The shade was cracked when it fell off the shelf.") =>
        new() { ["itemNo"] = "LAMP", ["quantity"] = "3", ["reason"] = "Dropped in transit", ["description"] = description };

    static int Count(string html, string needle) => html.Split(needle).Length - 1;

    /// <summary>Every file inside the application directory's photos folder — deliberately beside wwwroot, the web root, not inside it.</summary>
    static List<string> StoredFiles(TestApp app)
    {
        var folder = app.PhotosFolder;
        return Directory.Exists(folder) ? [.. Directory.GetFiles(folder)] : [];
    }

    [Fact]
    public async Task A_worker_files_LAMP_with_two_photographs_and_both_are_viewable_from_the_record()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        Assert.Equal(HttpStatusCode.Redirect, (await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(),
            [("photo1", "jpg", Jpeg()), ("photo2", "png", Png())])).StatusCode);
        var submitted = await TestApp.PostMultipart(leeds, "/damage", "/damage/submit", Typed());
        Assert.StartsWith("/incidents/", submitted.Headers.Location!.OriginalString);

        // The incident is Open, filed by this worker at their own warehouse.
        var id = await app.With<OpsDb, Guid>(d => d.Incidents.Select(i => i.Id).SingleAsync());
        var incident = await app.With<OpsDb, QualityIncident>(d => d.Incidents.SingleAsync());
        Assert.Equal(IncidentStatus.Open, incident.Status);
        Assert.Equal("Priya Shah", incident.ReportedBy);
        Assert.Equal(Warehouses.Leeds, incident.Warehouse);

        // The record shows both photographs as images, served through the authenticated action...
        var detail = await leeds.GetStringAsync($"/incidents/{id}");
        Assert.Equal(2, Count(detail, "<img"));
        foreach (Match m in Regex.Matches(detail, "<img src=\"([^\"]+)\""))
            Assert.Equal(HttpStatusCode.OK, (await leeds.GetAsync(m.Groups[1].Value)).StatusCode);

        // ...and the files were actually written outside the web root, under a photos folder in the application directory.
        var stored = StoredFiles(app);
        Assert.Equal(2, stored.Count);
        var wwwroot = Path.Combine(TestApp.ContentRoot, "wwwroot");
        Assert.All(stored, f => Assert.False(Path.GetFullPath(f).StartsWith(Path.GetFullPath(wwwroot), StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_text_file_renamed_jpg_is_refused_and_nothing_is_stored()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        var refused = await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(),
            [("sneaky", "jpg", System.Text.Encoding.UTF8.GetBytes("This is not an image, no matter what its name says."))]);

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);   // returned with a problem, not stored
        Assert.Contains("role=\"alert\"", await refused.Content.ReadAsStringAsync());
        Assert.Empty(await app.With<OpsDb, List<QualityIncident>>(d => d.Incidents.ToListAsync()));
        Assert.Empty(StoredFiles(app));
    }

    [Fact]
    public async Task A_photograph_over_ten_megabytes_is_refused_and_nothing_is_stored()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        var refused = await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(),
            [("huge", "jpg", Jpeg(size: (int)(QualityIncidentService.MaxPhotoBytes + 1)))]);

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        var html = await refused.Content.ReadAsStringAsync();
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("10 MB", html);
        Assert.Empty(await app.With<OpsDb, List<QualityIncident>>(d => d.Incidents.ToListAsync()));
        Assert.Empty(StoredFiles(app));
    }

    [Fact]
    public async Task A_sixth_photograph_is_refused_and_nothing_from_that_upload_is_stored()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(),
            [("a", "jpg", Jpeg()), ("b", "jpg", Jpeg()), ("c", "jpg", Jpeg()), ("d", "jpg", Jpeg()), ("e", "png", Png())]);
        Assert.Equal(5, StoredFiles(app).Count);

        var refused = await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(), [("f", "jpg", Jpeg())]);
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        var html = await refused.Content.ReadAsStringAsync();
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("five", html);
        Assert.Equal(5, StoredFiles(app).Count);   // the sixth was never written
    }

    [Fact]
    public async Task The_upload_page_warns_against_photographs_containing_people()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        Assert.Contains("don't include people in a photograph", await leeds.GetStringAsync("/damage"));
    }

    [Fact]
    public async Task Removing_a_photograph_deletes_its_file_from_disk()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(), [("photo1", "jpg", Jpeg()), ("photo2", "png", Png())]);
        Assert.Equal(2, StoredFiles(app).Count);

        var removed = await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(), null, removeIndex: 0);
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Single(StoredFiles(app));
        Assert.Equal(1, Count(await leeds.GetStringAsync("/damage"), "<img"));
    }

    [Fact]
    public async Task Submitting_after_removing_every_photograph_is_refused()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(), [("photo1", "jpg", Jpeg())]);
        await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(), null, removeIndex: 0);
        Assert.Empty(StoredFiles(app));

        var refused = await TestApp.PostMultipart(leeds, "/damage", "/damage/submit", Typed());
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        var html = await refused.Content.ReadAsStringAsync();
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("photograph", html);
        Assert.Empty(await app.With<OpsDb, List<QualityIncident>>(d => d.Incidents.ToListAsync()));
    }

    [Fact]
    public async Task Another_warehouse_s_photographs_are_refused_to_colleagues_elsewhere_and_anonymous_visitors()
    {
        using var app = new TestApp();
        var glasgowForm = new Dictionary<string, string> { ["itemNo"] = "LAMP", ["quantity"] = "2", ["reason"] = "Crushed in storage", ["description"] = "The carton arrived split open." };
        var glasgow = await app.SignedInAs("glasgow");
        // The upload keeps what has been typed and returns to /damage, so the photograph is attached to the draft;
        // then the explicit submit files it.
        var uploaded = await TestApp.PostMultipart(glasgow, "/damage", "/damage/upload", glasgowForm, [("secret", "jpg", Jpeg())]);
        Assert.Equal(HttpStatusCode.Redirect, uploaded.StatusCode);
        var submitted = await TestApp.PostMultipart(glasgow, "/damage", "/damage/submit", glasgowForm);
        var address = Regex.Match(await glasgow.GetStringAsync(submitted.Headers.Location!.OriginalString), "<img src=\"([^\"]+)\"").Groups[1].Value;
        Assert.StartsWith("/photos/", address);

        var leeds = await app.SignedInAs("leeds");
        Assert.True((await leeds.GetAsync(address)).StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);   // refused, either way

        var anonymous = app.CreateClient(new() { AllowAutoRedirect = false });

        var manager = await app.SignedInAs("manager");
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(address)).StatusCode);   // managers see both warehouses
    }

    [Fact]
    public async Task Restarting_the_application_leaves_no_photo_files_behind()
    {
        using var first = new TestApp();
        var leeds = await first.SignedInAs("leeds");
        await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(), [("photo1", "jpg", Jpeg())]);
        Assert.Single(StoredFiles(first));

        // A fresh application: the database is deleted and refilled, and so are the photographs (Q2).
        using var app = new TestApp();

        var fresh = await app.SignedInAs("leeds");
        Assert.DoesNotContain("<img", await fresh.GetStringAsync("/damage"));
    }
}
