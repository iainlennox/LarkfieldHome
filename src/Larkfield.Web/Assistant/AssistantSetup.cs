using System.ClientModel;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Larkfield.Web.Assistant;

public static class AssistantSetup
{
    /// <summary>
    /// Any endpoint that works like OpenAI's: hosted or local. The key comes from OPENROUTER_API_KEY or user secrets, never from a file in the repository.
    /// Without a key for a hosted model, the application runs without an assistant.
    /// </summary>
    public static IServiceCollection AddAssistant(this IServiceCollection services, IConfiguration configuration)
    {
        if (CreateModel(configuration) is { } model) services.AddSingleton(model);
        services.AddSingleton<ConversationStore>();
        services.AddSingleton<PolicySearch>();
        services.AddScoped<OpsTools>();
        services.AddScoped<AssistantService>();
        return services;
    }

    public static IChatClient? CreateModel(IConfiguration configuration)
    {
        var endpoint = new Uri(configuration["Assistant:Endpoint"] ?? "https://openrouter.ai/api/v1");
        var key = configuration["OPENROUTER_API_KEY"] ?? configuration["Assistant:ApiKey"];
        if (string.IsNullOrWhiteSpace(key))
        {
            if (!endpoint.IsLoopback) return null;
            key = "local";
        }
        return new OpenAI.Chat.ChatClient(configuration["Assistant:Model"] ?? "qwen/qwen4-35b-a3b", new ApiKeyCredential(key), new OpenAIClientOptions { Endpoint = endpoint }).AsIChatClient();
    }
}
