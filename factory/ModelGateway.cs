using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Larkfield.Factory;

public record Usage(long Input, long Output, decimal Cost)
{
    public static Usage operator +(Usage a, Usage b) => new(a.Input + b.Input, a.Output + b.Output, a.Cost + b.Cost);
    public static readonly Usage None = new(0, 0, 0);
}

/// <summary>
/// The sandbox's only way out. It listens on a socket file, adds the API key, always uses the configured model, and stops at the spending limit.
/// The key never enters the sandbox.
/// </summary>
public sealed class ModelGateway : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly Lock gate = new();
    public Usage Used { get; private set; } = Usage.None;
    public string SocketFolder { get; }

    private ModelGateway(WebApplication app, string folder) { this.app = app; SocketFolder = folder; }

    public static async Task<ModelGateway> StartAsync(Uri endpoint, string key, string model, decimal limit)
    {
        var folder = Directory.CreateTempSubdirectory("larkfield-gateway-").FullName;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => { k.ListenUnixSocket(Path.Combine(folder, "model.sock")); k.Limits.MaxRequestBodySize = 50_000_000; });
        var gateway = new ModelGateway(builder.Build(), folder);
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };

        gateway.app.MapPost("/v1/chat/completions", async (HttpContext context) =>
        {
            if (gateway.Used.Cost >= limit)
            {
                context.Response.StatusCode = 402;
                await context.Response.WriteAsync("""{"error":{"message":"The factory's spending limit for this step has been reached."}}""");
                return;
            }
            var body = (await JsonNode.ParseAsync(context.Request.Body))!.AsObject();
            body["model"] = model;
            body["usage"] = new JsonObject { ["include"] = true };

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new("Bearer", key);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = response.Content.Headers.ContentType?.ToString();

            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
            while (await reader.ReadLineAsync(context.RequestAborted) is { } line)
            {
                gateway.Count(line);
                await context.Response.WriteAsync(line + "\n");
                await context.Response.Body.FlushAsync();
            }
        });
        await gateway.app.StartAsync();
        return gateway;
    }

    private void Count(string line)
    {
        if (!line.Contains("\"usage\"")) return;
        try
        {
            if (JsonNode.Parse(line.StartsWith("data:") ? line[5..] : line)?["usage"] is not JsonObject usage) return;
            var add = new Usage((long?)usage["prompt_tokens"] ?? 0, (long?)usage["completion_tokens"] ?? 0, (decimal?)usage["cost"] ?? 0);
            lock (gate) Used += add;
        }
        catch (System.Text.Json.JsonException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        Directory.Delete(SocketFolder, true);
    }
}
