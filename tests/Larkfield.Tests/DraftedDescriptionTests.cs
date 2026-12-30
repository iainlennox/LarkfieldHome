using System.Net;
using Larkfield.Web.Data;
using Larkfield.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace Larkfield.Tests;

/// <summary>The model-drafted description on /damage (AC4, AC5): drafted once photographs are attached, never over the worker's own words, and filing always goes ahead.</summary>
[Collection("Photos")]   // its applications clear the shared photos folder at start, like every other TestApp
public class DraftedDescriptionTests : IDisposable
{
    readonly List<TestApp> apps = [];
    public void Dispose() { foreach (var app in apps) app.Dispose(); }

    static byte[] Jpeg() => [0xFF, 0xD8, 0xFF, 0x42, 0x42, 0x42, 0x42, 0xFF, 0xD9];
    const string Draft = "The lampshade is cracked along one edge.";

    TestApp NewApp(IChatClient? model = null) { var app = new TestApp { Model = model }; apps.Add(app); return app; }

    static Dictionary<string, string> Typed(string description = "") =>
        new() { ["itemNo"] = "LAMP", ["quantity"] = "3", ["reason"] = "Dropped in transit", ["description"] = description };

    /// <summary>A fake model whose reply says whether it saw image data for the photographs.</summary>
    sealed class FakeModel : IChatClient
    {
        public List<bool> SawImages { get; } = [];
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            SawImages.Add(messages.SelectMany(m => m.Contents).OfType<DataContent>().Any());
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Draft)));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task Photographs_fill_an_empty_description_and_the_workers_edit_is_stored_exactly()
    {
        var model = new FakeModel();
        var app = NewApp(model);
        var leeds = await app.SignedInAs("leeds");

        // Uploading photographs fills the empty textarea with the model's drafted text.
        var uploaded = await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(), [("photo1", "jpg", Jpeg())]);
        Assert.Equal(HttpStatusCode.Redirect, uploaded.StatusCode);
        var page = await leeds.GetStringAsync("/damage");
        Assert.Contains(Draft, page);
        Assert.Contains("<img", page);

        // The worker edits the draft before submitting: exactly their edited text lands on the record, character for character.
        var edited = "A long crack runs down the left of the shade; the fitting is bent.";
        var submitted = await TestApp.PostMultipart(leeds, "/damage", "/damage/submit", Typed(edited));
        Assert.StartsWith("/incidents/", submitted.Headers.Location!.OriginalString);
        var incident = await app.With<OpsDb, QualityIncident>(d => d.Incidents.SingleAsync());
        Assert.Equal(edited, incident.Description);

        // The model was sent image data for the photograph — file bytes, not storage addresses.
        Assert.All(model.SawImages, seen => Assert.True(seen));
    }

    [Fact]
    public async Task Without_a_model_nothing_is_drafted_and_the_workers_own_description_files()
    {
        var app = NewApp();   // no model registered at all
        var leeds = await app.SignedInAs("leeds");

        var uploaded = await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(), [("photo1", "jpg", Jpeg())]);
        Assert.Equal(HttpStatusCode.Redirect, uploaded.StatusCode);
        Assert.EndsWith("note=no-draft", uploaded.Headers.Location!.OriginalString);   // the worker is told to write it themselves
        var page = await leeds.GetStringAsync(uploaded.Headers.Location!);
        // The layout HTML-escapes the em dash in the drafted message, so only a plain substring is checked.
        Assert.Contains("No description could be drafted", page);
        Assert.DoesNotContain(Draft, page);

        // Filing is unaffected: the worker writes the description themselves and submits successfully.
        var written = "The glass panel shattered against the shelf edge.";
        var submitted = await TestApp.PostMultipart(leeds, "/damage", "/damage/submit", Typed(written));
        Assert.StartsWith("/incidents/", submitted.Headers.Location!.OriginalString);
        var incident = await app.With<OpsDb, QualityIncident>(d => d.Incidents.SingleAsync());
        Assert.Equal(written, incident.Description);
    }

    [Fact]
    public async Task A_failing_model_drafts_nothing_but_the_upload_and_submission_both_succeed()
    {
        var app = NewApp(new ScriptedModel(new HttpRequestException("the endpoint is down")));
        var leeds = await app.SignedInAs("leeds");

        // Nothing was drafted, so the upload succeeds and leads back to the report with the message asking the worker to write it.
        var uploaded = await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(), [("photo1", "jpg", Jpeg())]);
        Assert.Equal(HttpStatusCode.Redirect, uploaded.StatusCode);
        var page = await leeds.GetStringAsync(uploaded.Headers.Location!);
        Assert.Contains("No description could be drafted", page);   // the same escaping applies here; only a plain substring is checked
        Assert.Contains("<img", page);   // the photograph is attached regardless

        var written = "Cracked on impact with a pallet.";
        var submitted = await TestApp.PostMultipart(leeds, "/damage", "/damage/submit", Typed(written));
        Assert.StartsWith("/incidents/", submitted.Headers.Location!.OriginalString);
        Assert.Equal(written, (await app.With<OpsDb, QualityIncident>(d => d.Incidents.SingleAsync())).Description);
    }

    [Fact]
    public async Task Uploading_over_a_written_description_leaves_the_workers_words_untouched()
    {
        var model = new FakeModel();
        var app = NewApp(model);
        var leeds = await app.SignedInAs("leeds");

        // A description already in the box when the photographs arrive: the model's words never replace it.
        var workersOwn = "Written by Priya before the photographs were taken.";
        var uploaded = await TestApp.PostMultipart(leeds, "/damage", "/damage/upload", Typed(workersOwn), [("photo1", "jpg", Jpeg())]);
        Assert.Equal(HttpStatusCode.Redirect, uploaded.StatusCode);
        var page = await leeds.GetStringAsync("/damage");
        Assert.Contains(workersOwn, page);
        Assert.DoesNotContain(Draft, page);

        var submitted = await TestApp.PostMultipart(leeds, "/damage", "/damage/submit", Typed(workersOwn));
        Assert.StartsWith("/incidents/", submitted.Headers.Location!.OriginalString);
        Assert.Equal(workersOwn, (await app.With<OpsDb, QualityIncident>(d => d.Incidents.SingleAsync())).Description);
    }
}
