using System.Net;
using System.Text.RegularExpressions;
using Larkfield.Web.Data;
using Larkfield.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace Larkfield.Tests;

/// <summary>Uses the real pages, filling in the report form the way a browser would.</summary>
public class QualityIncidentTests
{
    static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6];
    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2];
    static readonly (string, byte[])[] TwoPhotos = [("one.jpg", Jpeg), ("two.png", Png)];

    static async Task<string> Page(HttpClient client, string address = "/damage") => WebUtility.HtmlDecode(await client.GetStringAsync(address));

    /// <summary>Posts the form with one of its buttons and follows the redirect. Values not given are left as the page has them.</summary>
    static async Task<string> Press(HttpClient client, string action, (string Name, byte[] Content)[]? photos = null, string? item = "LAMP", string? quantity = "3",
        string? reason = "Dropped from a pallet", string? description = "Cracked base", Guid? reportId = null, Dictionary<string, string>? extra = null)
    {
        var html = await client.GetStringAsync("/damage");
        var form = new MultipartFormDataContent
        {
            { new StringContent(Regex.Match(html, "__RequestVerificationToken\"[^>]*value=\"([^\"]+)").Groups[1].Value), "__RequestVerificationToken" },
            { new StringContent(reportId?.ToString() ?? ReportId(html).ToString()), "reportId" },
            { new StringContent(item ?? ""), "itemNo" }, { new StringContent(quantity ?? ""), "quantity" },
            { new StringContent(reason ?? ""), "reason" }, { new StringContent(description ?? ""), "description" },
        };
        foreach (var (key, value) in extra ?? []) form.Add(new StringContent(value), key);
        foreach (var (name, content) in photos ?? []) form.Add(new ByteArrayContent(content), "photos", name);
        var response = await client.PostAsync("/damage/" + action, form);
        return response.StatusCode == HttpStatusCode.Redirect ? await Page(client, response.Headers.Location!.OriginalString) : WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    static Guid ReportId(string html) => Guid.Parse(Regex.Match(html, "name=\"reportId\" value=\"([^\"]+)").Groups[1].Value);
    static List<string> Images(string html) => Regex.Matches(html, "<img src=\"([^\"]+)").Select(m => m.Groups[1].Value).ToList();
    static string Description(string html) => Regex.Match(html, "<textarea[^>]*>(.*?)</textarea>", RegexOptions.Singleline).Groups[1].Value;
    static string? Alert(string html) => Regex.Match(html, "role=\"alert\">(.*?)</p>") is { Success: true } m ? m.Groups[1].Value : null;
    static Task<List<QualityIncident>> Incidents(TestApp app) => app.With<OpsDb, List<QualityIncident>>(d => d.QualityIncidents.AsNoTracking().ToListAsync());

    static async Task<QualityIncident> File(TestApp app, HttpClient worker)
    {
        var before = (await Incidents(app)).Select(i => i.Id).ToList();
        await Press(worker, "submit", TwoPhotos);
        return (await Incidents(app)).Single(i => !before.Contains(i.Id));
    }

    [Fact]
    public async Task A_worker_files_an_incident_with_two_photographs()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        Assert.Contains("href=\"/damage\">Damaged stock</a>", await leeds.GetStringAsync("/tasks"));
        Assert.Contains("include people", await Page(leeds));
        Assert.DoesNotContain("Glasgow", await Page(leeds));

        Assert.Equal(2, Images(await Press(leeds, "upload", TwoPhotos, description: "")).Count);
        // The other warehouse is ignored if somebody posts it
        var filed = await Press(leeds, "submit", description: " Cracked base,\r\n\"two\" of 3 <b>chipped</b>. ", extra: new() { ["warehouse"] = "Glasgow" });

        var incident = Assert.Single(await Incidents(app));
        Assert.Equal(("LAMP", "Leeds", 3, "Dropped from a pallet", IncidentStatus.Open, "Priya Shah"), (incident.ItemNo, incident.Warehouse, incident.Quantity, incident.Reason, incident.Status, incident.ReportedBy));
        Assert.Equal(" Cracked base,\r\n\"two\" of 3 <b>chipped</b>. ", incident.Description);
        Assert.Equal(SeedData.Now.UtcDateTime, incident.ReportedAt);
        Assert.Contains(incident.Description, filed);
        Assert.Contains("11 Jan 2027", filed);

        var images = Images(filed);
        Assert.Equal(2, images.Count);
        Assert.Equal(Jpeg, await leeds.GetByteArrayAsync(images[0]));
        var png = await leeds.GetAsync(images[1]);
        Assert.Equal("image/png", png.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", png.Headers.GetValues("X-Content-Type-Options").Single());

        var list = await Page(leeds, "/incidents");
        Assert.Contains($"/incidents/{incident.Id}", list);
        Assert.Contains("Open", list);
        Assert.Empty(Images(await Page(leeds)));   // the next report starts empty
    }

    [Theory]
    [InlineData("GHOST", "3", "Dropped", "Cracked", true, "doesn't exist")]
    [InlineData("", "3", "Dropped", "Cracked", true, "Choose the damaged item")]
    [InlineData("LAMP", "0", "Dropped", "Cracked", true, "at least one")]
    [InlineData("LAMP", "-2", "Dropped", "Cracked", true, "at least one")]
    [InlineData("LAMP", "1.5", "Dropped", "Cracked", true, "whole number")]
    [InlineData("LAMP", "", "Dropped", "Cracked", true, "whole number")]
    [InlineData("LAMP", "3", " ", "Cracked", true, "why")]
    [InlineData("LAMP", "3", "Dropped", " ", true, "needs a description")]
    [InlineData("LAMP", "3", "Dropped", "Cracked", false, "at least one photograph")]
    public async Task An_incomplete_report_is_refused_and_keeps_what_was_typed(string item, string quantity, string reason, string description, bool photo, string problem)
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        if (photo) await Press(leeds, "upload", TwoPhotos);
        var html = await Press(leeds, "submit", item: item, quantity: quantity, reason: reason, description: description);
        Assert.Contains(problem, Alert(html));
        Assert.Contains($"value=\"{quantity}\"", html);
        Assert.Equal(photo ? 2 : 0, Images(html).Count);
        Assert.Empty(await Incidents(app));
    }

    [Fact]
    public async Task Only_five_JPEG_or_PNG_photographs_of_ten_megabytes_are_accepted()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        var tenMegabytes = new byte[10 * 1024 * 1024];
        Jpeg.CopyTo(tenMegabytes, 0);

        async Task Refused(string problem, int kept, params (string, byte[])[] files)
        {
            foreach (var action in new[] { "upload", "submit" })
            {
                var html = await Press(leeds, action, files);
                Assert.Contains(problem, Alert(html));
                Assert.Contains("Cracked base", Description(html));
                Assert.Equal(kept, Images(html).Count);
                Assert.Equal(kept, app.PhotoFiles);
            }
            Assert.Empty(await Incidents(app));
        }

        await Refused("isn't a JPEG or PNG", 0, ("notes.jpg", "Not a photograph"u8.ToArray()));
        await Refused("isn't a JPEG or PNG", 0, ("photo.gif", Jpeg));
        await Refused("isn't a JPEG or PNG", 0, ("empty.png", []));
        await Refused("isn't a JPEG or PNG", 0, ("good.jpg", Jpeg), ("bad.png", [1, 2, 3]));
        await Refused("over 10 MB", 0, ("big.jpg", [.. tenMegabytes, 0]));
        Assert.Contains("Choose at least one", Alert(await Press(leeds, "upload")));

        Assert.Null(Alert(await Press(leeds, "upload", [("exact.jpg", tenMegabytes)])));
        Assert.Null(Alert(await Press(leeds, "upload", [.. TwoPhotos, .. TwoPhotos])));
        await Refused("up to 5", 5, ("sixth.jpg", Jpeg));
    }

    [Fact]
    public async Task An_upload_too_large_to_read_is_explained()
    {
        using var app = new TestApp();
        Assert.Contains("too large", Alert(await Press(await app.SignedInAs("leeds"), "upload", [("huge.jpg", new byte[101 * 1024 * 1024])])));
    }

    [Fact]
    public async Task The_model_sees_the_photographs_and_the_worker_approves_its_draft()
    {
        var model = new ScriptedModel("The base is cracked.\nThe shade is \"dented\".");
        using var app = new TestApp { Model = model };
        var leeds = await app.SignedInAs("leeds");

        var html = await Press(leeds, "upload", TwoPhotos, description: "");
        Assert.Equal("The base is cracked.\nThe shade is \"dented\".", Description(html));
        Assert.Contains("drafted from your photographs", html);
        Assert.Equal([("image/jpeg", Jpeg.Length), ("image/png", Png.Length)], model.Sent.Single().SelectMany(m => m.Contents).OfType<DataContent>().Select(c => (c.MediaType, c.Data.Length)));
        Assert.Empty(model.ToolsOffered.Single());
        Assert.Empty(await Incidents(app));

        await Press(leeds, "submit", description: "The base is cracked. The shade is fine.");
        Assert.Equal("The base is cracked. The shade is fine.", (await Incidents(app)).Single().Description);
        Assert.Single(model.Sent);
    }

    [Fact]
    public async Task A_draft_is_replaced_by_a_newer_one_but_the_workers_own_words_are_not()
    {
        var model = new ScriptedModel("First\ndraft.", "Second draft.");
        using var app = new TestApp { Model = model };
        var leeds = await app.SignedInAs("leeds");
        await Press(leeds, "upload", [("one.jpg", Jpeg)], description: "");
        var html = await Press(leeds, "upload", [("two.jpg", Jpeg)], description: "First\r\ndraft.");
        Assert.Equal("Second draft.", Description(html));
        Assert.Equal(2, model.Sent[1].SelectMany(m => m.Contents).OfType<DataContent>().Count());

        html = await Press(leeds, "remove/" + Images(html)[0].Split('/')[^1], description: "Second draft.");
        Assert.Equal("Second draft.", Description(html));
        Assert.Contains("have changed since", html);

        Assert.Equal("My own words.", Description(await Press(leeds, "upload", [("three.jpg", Jpeg)], description: "My own words.")));
        Assert.Equal(2, model.Sent.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("fails")]
    public async Task Without_a_draft_the_worker_writes_the_description(string? reply)
    {
        using var app = new TestApp { Model = reply is null ? null : new ScriptedModel(reply == "" ? reply : new HttpRequestException("gone")) };
        var leeds = await app.SignedInAs("leeds");
        var html = await Press(leeds, "upload", TwoPhotos, description: "");
        Assert.Equal("", Description(html));
        Assert.Contains("Write one yourself", html);
        Assert.Contains("Quality incident", await Press(leeds, "submit", description: "I wrote this."));
        Assert.Equal("I wrote this.", (await Incidents(app)).Single().Description);
    }

    [Fact]
    public async Task Photographs_chosen_but_not_uploaded_are_drafted_before_anything_is_filed()
    {
        using var app = new TestApp { Model = new ScriptedModel("A cracked base.") };
        var leeds = await app.SignedInAs("leeds");
        var html = await Press(leeds, "submit", TwoPhotos, description: "");
        Assert.Contains("needs a description", Alert(html));
        Assert.Equal("A cracked base.", Description(html));
        Assert.Empty(await Incidents(app));
    }

    [Fact]
    public async Task A_draft_that_arrives_after_the_photographs_change_is_dropped()
    {
        var (asked, answer) = (new TaskCompletionSource(), new TaskCompletionSource<string>());
        using var app = new TestApp { Model = new ScriptedModel((Func<Task<string>>)(() => { asked.SetResult(); return answer.Task; })) };
        var leeds = await app.SignedInAs("leeds");
        var upload = Press(leeds, "upload", TwoPhotos, description: "");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await Press(leeds, "discard");
        answer.SetResult("Too late.");
        await upload;
        Assert.Equal("", Description(await Page(leeds)));
        Assert.Equal(0, app.PhotoFiles);
    }

    [Fact]
    public async Task Removing_a_photograph_deletes_its_file()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        var images = Images(await Press(leeds, "upload", TwoPhotos));
        Assert.Equal(2, app.PhotoFiles);
        foreach (var image in images) await Press(leeds, "remove/" + image.Split('/')[^1], quantity: "7", description: "Kept");
        Assert.Equal(0, app.PhotoFiles);
        Assert.Equal(HttpStatusCode.NotFound, (await leeds.GetAsync(images[0])).StatusCode);

        var html = await Page(leeds);
        Assert.Contains("value=\"7\"", html);
        Assert.Equal("Kept", Description(html));
        Assert.Contains("at least one photograph", Alert(await Press(leeds, "submit")));
        Assert.Contains("already been removed", Alert(await Press(leeds, "remove/" + images[0].Split('/')[^1])));
    }

    [Fact]
    public async Task An_unfinished_report_is_kept_for_its_worker_only_until_it_is_discarded()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        await Press(leeds, "upload", TwoPhotos);
        await Press(leeds, "save", item: "VASE", quantity: "4", description: "Half written");

        var html = await Page(await app.SignedInAs("leeds"));
        Assert.Equal("Half written", Description(html));
        Assert.Contains("value=\"VASE\" selected", html);
        var images = Images(html);
        Assert.Equal(2, images.Count);

        var glasgow = await app.SignedInAs("glasgow");
        Assert.Empty(Images(await Page(glasgow)));
        Assert.Equal(HttpStatusCode.NotFound, (await glasgow.GetAsync(images[0])).StatusCode);
        Assert.StartsWith("/denied", (await (await app.SignedInAs("manager")).GetAsync(images[0])).Headers.Location!.PathAndQuery);

        html = await Press(leeds, "discard");
        Assert.Empty(Images(html));
        Assert.Equal("", Description(html));
        Assert.Equal(0, app.PhotoFiles);
        Assert.Empty(await Incidents(app));

        // Saved in the background by a page that belonged to the discarded report
        await Press(leeds, "save", reportId: Guid.NewGuid());
        Assert.Equal("", Description(await Page(leeds)));
    }

    [Fact]
    public async Task Pressing_submit_twice_files_one_incident()
    {
        using var app = new TestApp();
        var leeds = await app.SignedInAs("leeds");
        var id = ReportId(await Page(leeds));
        await Press(leeds, "submit", TwoPhotos, reportId: id);
        var again = await Press(leeds, "submit", TwoPhotos, reportId: id);
        Assert.Contains("already been submitted", Alert(again));
        Assert.Contains("Quality incident: Table lamp", again);
        Assert.Single(await Incidents(app));
        Assert.Equal(2, app.PhotoFiles);
    }

    [Fact]
    public async Task Warehouse_staff_only_see_their_own_warehouses_incidents()
    {
        using var app = new TestApp();
        var incident = await File(app, await app.SignedInAs("leeds"));
        var photo = $"/incidents/{incident.Id}/photos/{incident.Photos[0]}";

        var glasgow = await app.SignedInAs("glasgow");
        Assert.DoesNotContain(incident.Id.ToString(), await glasgow.GetStringAsync("/incidents"));
        foreach (var address in new[] { $"/incidents/{incident.Id}", photo })
            Assert.Equal(HttpStatusCode.NotFound, (await glasgow.GetAsync(address)).StatusCode);

        foreach (var person in new[] { "planner", "manager" })
        {
            var client = await app.SignedInAs(person);
            Assert.Contains(incident.Id.ToString(), await client.GetStringAsync("/incidents"));
            Assert.Equal(Jpeg, await client.GetByteArrayAsync(photo));
        }
        var anonymous = app.CreateClient(new() { AllowAutoRedirect = false });
        Assert.StartsWith("/sign-in", (await anonymous.GetAsync(photo)).Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Only_warehouse_staff_can_report()
    {
        using var app = new TestApp();
        foreach (var person in new[] { "planner", "manager" })
        {
            var client = await app.SignedInAs(person);
            Assert.StartsWith("/denied", (await client.GetAsync("/damage")).Headers.Location!.PathAndQuery);
            Assert.StartsWith("/denied", (await TestApp.Post(client, "/incidents", "/damage/submit", [])).Headers.Location!.PathAndQuery);
            var user = Persona.All.Single(p => p.Key == person).ToPrincipal("test");
            Assert.Contains("Only warehouse staff", await app.With<QualityIncidentService, string?>(s => s.SubmitAsync(user, new DamageForm())));
        }
    }

    [Fact]
    public async Task A_manager_counts_and_closes_incidents()
    {
        using var app = new TestApp();
        var manager = await app.SignedInAs("manager");
        foreach (var page in new[] { "/", "/incidents" }) Assert.Contains("0 open incidents", await manager.GetStringAsync(page));

        var first = await File(app, await app.SignedInAs("leeds"));
        foreach (var page in new[] { "/", "/incidents" }) Assert.Contains("1 open incident<", await manager.GetStringAsync(page));
        app.Clock.Now += TimeSpan.FromMinutes(5);
        var second = await File(app, await app.SignedInAs("glasgow"));
        var list = await manager.GetStringAsync("/incidents");
        Assert.Contains("2 open incidents", list);
        Assert.True(list.IndexOf(second.Id.ToString()) < list.IndexOf(first.Id.ToString()));

        var details = $"/incidents/{first.Id}";
        foreach (var person in new[] { "planner", "leeds" })
        {
            var client = await app.SignedInAs(person);
            Assert.DoesNotContain("Close incident", await client.GetStringAsync(details));
            Assert.DoesNotContain("open incident", await client.GetStringAsync("/incidents"));
            Assert.StartsWith("/denied", (await TestApp.Post(client, details, details + "/close", [])).Headers.Location!.PathAndQuery);
        }

        app.Clock.Now += TimeSpan.FromHours(1);
        await TestApp.Post(manager, details, details + "/close", []);
        var html = await manager.GetStringAsync(details);
        Assert.Contains("11 Jan 2027 10:05</time> by Tom Reid", html);
        Assert.DoesNotContain("Close incident", html);
        Assert.DoesNotContain("<textarea", html);

        app.Clock.Now += TimeSpan.FromHours(1);
        await TestApp.Post(manager, "/", details + "/close", []);
        Assert.Equal("That incident has already been dealt with.", Alert(await manager.GetStringAsync(details)));
        Assert.Contains("10:05</time> by Tom Reid", await manager.GetStringAsync(details));
        Assert.Contains("1 open incident<", await manager.GetStringAsync("/"));
        Assert.Equal(first.Description, (await Incidents(app)).Single(i => i.Id == first.Id).Description);
    }

    [Fact]
    public async Task Photographs_are_deleted_with_the_database_at_the_start()
    {
        using var app = new TestApp();
        Directory.CreateDirectory(app.PhotoFolder);
        await System.IO.File.WriteAllBytesAsync(Path.Combine(app.PhotoFolder, "old.jpg"), Jpeg);
        await app.SignedInAs("leeds");
        Assert.Equal(0, app.PhotoFiles);
    }
}
