using System.Net;
using System.Text.RegularExpressions;
using Larkfield.Web.Data;
using Larkfield.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Larkfield.Tests;

public class FixedClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = SeedData.Now;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>The real application with its own database file and a clock the test controls. The outbox only runs when asked.</summary>
public sealed class TestApp : WebApplicationFactory<Program>
{
    private readonly string folder = Directory.CreateTempSubdirectory("larkfield-").FullName;
    public FixedClock Clock { get; } = new();
    public IChatClient? Model { get; init; }

    /// <summary>The application directory used by every instance: the web project itself, so photographs are written where
    /// Program writes them and tests can confirm they sit outside wwwroot.</summary>
    public static readonly string ContentRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Larkfield.Web"));
    /// <summary>This instance's photos folder inside it: outside wwwroot, under a photos folder in the application directory.</summary>
    public string PhotosFolder => Path.Combine(ContentRoot, "Photos");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database", Path.Combine(folder, "test.db"));
        builder.UseContentRoot(ContentRoot);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.RemoveAll<IChatClient>();   // never call a real model from a test
            if (Model is not null) services.AddSingleton(Model);
            services.Remove(services.Last(s => s.ServiceType == typeof(IHostedService) && s.ImplementationFactory is not null));
        });
    }

    public async Task<T> With<TService, T>(Func<TService, Task<T>> use) where TService : notnull
    {
        using var scope = Services.CreateScope();
        return await use(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public Task DispatchAsync() => Services.GetRequiredService<OutboxDispatcher>().DispatchAsync(default);

    public async Task<HttpClient> SignedInAs(string persona)
    {
        var client = CreateClient(new() { AllowAutoRedirect = false });
        var response = await Post(client, "/sign-in", "/sign-in", new() { ["persona"] = persona });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return client;
    }

    private static Dictionary<string, string> Tokenised(string token, Dictionary<string, string> fields)
        => new(fields) { ["__RequestVerificationToken"] = token };

    /// <summary>The antiforgery token the given page's own form carries. Each token works once per session, so requests sharing a
    /// session cookie must not be in flight at the same time.</summary>
    private static string TokenOf(HttpClient client, string html) => Regex.Match(html, "__RequestVerificationToken\"[^>]*value=\"([^\"]+)").Groups[1].Value;

    public static async Task<HttpResponseMessage> Post(HttpClient client, string page, string url, Dictionary<string, string> form)
    {
        var html = await client.GetStringAsync(page);
        return await client.PostAsync(url, new FormUrlEncodedContent(Tokenised(TokenOf(client, html), form)));
    }

    /// <summary>Posts a multipart form (as the damage page does with its file input), carrying the antiforgery token.
    /// The action field names the pressed button exactly as the page's own hidden fields do; without it the post
    /// could not have come from the form. The button is inferred: a removal removes, chosen files upload, otherwise submit.</summary>
    public static async Task<HttpResponseMessage> PostMultipart(HttpClient client, string page, string url,
        Dictionary<string, string> fields, List<(string Name, string FileName, byte[] Content)>? files = null, int removeIndex = -1, string action = "")
    {
        var html = await client.GetStringAsync(page);
        var content = new MultipartFormDataContent();
        content.Add(new StringContent(TokenOf(client, html)), "__RequestVerificationToken");
        content.Add(new StringContent(action.Length > 0 ? action : removeIndex >= 0 ? "remove" : files is { Count: > 0 } ? "upload" : "submit"), "action");
        foreach (var field in fields) content.Add(new StringContent(field.Value), field.Key);
        if (removeIndex >= 0) content.Add(new StringContent(removeIndex.ToString()), "removeIndex");
        foreach (var file in files ?? [])
            content.Add(new ByteArrayContent(file.Content), "photos", $"{file.Name}.{file.FileName}");
        return await client.PostAsync(url, content);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(folder)) Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(folder)) Directory.Delete(folder, true);   // the shared content root stays; Program clears the photos with the database
    }
}
