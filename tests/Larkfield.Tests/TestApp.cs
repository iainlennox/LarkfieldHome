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

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database", Path.Combine(folder, "test.db"));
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

    public static async Task<HttpResponseMessage> Post(HttpClient client, string page, string url, Dictionary<string, string> form)
    {
        var html = await client.GetStringAsync(page);
        form["__RequestVerificationToken"] = Regex.Match(html, "__RequestVerificationToken\"[^>]*value=\"([^\"]+)").Groups[1].Value;
        return await client.PostAsync(url, new FormUrlEncodedContent(form));
    }

    /// <summary>Posts a multipart form (as the damage page does with its file input), carrying the antiforgery token.</summary>
    public static async Task<HttpResponseMessage> PostMultipart(HttpClient client, string page, string url,
        Dictionary<string, string> fields, List<(string Name, string FileName, byte[] Content)>? files = null, int removeIndex = -1)
    {
        var html = await client.GetStringAsync(page);
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(Regex.Match(html, "__RequestVerificationToken\"[^>]*value=\"([^\"]+)").Groups[1].Value), "__RequestVerificationToken");
        foreach (var field in fields) content.Add(new StringContent(field.Value), field.Key);
        if (removeIndex >= 0) content.Add(new StringContent(removeIndex.ToString()), "removeIndex");
        foreach (var file in files ?? [])
            content.Add(new ByteArrayContent(file.Content), "photos", $"{file.Name}.{file.FileName}");
        return await client.PostAsync(url, content);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(folder)) { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(folder, true); }
    }
}
