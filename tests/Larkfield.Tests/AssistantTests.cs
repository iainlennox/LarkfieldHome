using System.Security.Claims;
using System.Text.Json;
using Larkfield.Web.Assistant;
using Larkfield.Web.Data;
using Larkfield.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace Larkfield.Tests;

/// <summary>Plays back fixed replies, so these tests are about the application's rules and not a model's judgement.</summary>
public class ScriptedModel(params object[] replies) : IChatClient
{
    private readonly Queue<object> queue = new(replies);
    public List<List<string>> ToolsOffered { get; } = [];
    public List<List<ChatMessage>> Sent { get; } = [];

    public static FunctionCallContent Call(string name, object? arguments = null) => new(Guid.NewGuid().ToString("n"), name,
        arguments is null ? null : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(arguments)));

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ToolsOffered.Add(options?.Tools?.Select(t => t.Name).ToList() ?? []);
        Sent.Add(messages.ToList());
        return queue.Dequeue() switch
        {
            Exception ex => throw ex,
            Func<Task<string>> slow => ReplyLater(slow),
            FunctionCallContent call => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [call]))),
            var text => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, (string)text)))
        };
    }

    private static async Task<ChatResponse> ReplyLater(Func<Task<string>> reply) => new(new ChatMessage(ChatRole.Assistant, await reply()));

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

public class AssistantTests
{
    static readonly object Lamps = new { itemNo = "LAMP", from = "Leeds", to = "Glasgow", quantity = 20 };
    static ClaimsPrincipal User(string key) => Persona.All.Single(p => p.Key == key).ToPrincipal("test");
    static Task<int> Transfers(TestApp app) => app.With<OpsDb, int>(d => d.Transfers.CountAsync());
    static Task<int> Ask(TestApp app, Conversation c, string question, string user = "planner") =>
        app.With<AssistantService, int>(async s => { await s.AskAsync(c, User(user), question); return 0; });
    static Task<int> Decide(TestApp app, Conversation c, string id, bool yes) =>
        app.With<AssistantService, int>(async s => { await s.DecideAsync(c, User("planner"), id, yes); return 0; });

    [Fact]
    public async Task A_confirmed_request_is_made_once_and_later_questions_do_not_repeat_it()
    {
        using var app = new TestApp { Model = new ScriptedModel(ScriptedModel.Call("request_transfer", Lamps), "Requested.", ScriptedModel.Call("get_stock", new { item = "lamp" }), "Answer.") };
        var chat = new Conversation("x");
        await Ask(app, chat, "Move 20 lamps from Leeds");
        Assert.Equal(0, await Transfers(app));
        Assert.Equal("Request a transfer of 20 LAMP from Leeds to Glasgow", AssistantService.Describe(chat.Waiting!));

        var id = chat.Waiting!.RequestId;
        await Decide(app, chat, id, true);
        await Decide(app, chat, id, true);
        Assert.Equal(1, await Transfers(app));

        await Ask(app, chat, "How many lamps are there?");
        Assert.Null(chat.Problem);
        Assert.Equal(1, await Transfers(app));
        Assert.Equal(TransferStatus.Proposed, await app.With<OpsDb, TransferStatus>(d => d.Transfers.Select(t => t.Status).SingleAsync()));
    }

    [Fact]
    public async Task Saying_no_or_asking_something_else_writes_nothing()
    {
        using var app = new TestApp { Model = new ScriptedModel(ScriptedModel.Call("request_transfer", Lamps), "OK, I won't.", ScriptedModel.Call("request_transfer", Lamps), "Something else.") };
        var chat = new Conversation("x");
        await Ask(app, chat, "Move 20 lamps");
        await Decide(app, chat, chat.Waiting!.RequestId, false);
        Assert.Contains("The user chose not to", AssistantService.Json(chat.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result));
        await Ask(app, chat, "Move 20 lamps");
        await Ask(app, chat, "What day is it?");
        Assert.Null(chat.Waiting);
        Assert.Null(chat.Problem);
        Assert.Equal(0, await Transfers(app));
    }

    [Fact]
    public async Task If_the_model_fails_after_a_confirmation_the_request_is_not_repeated()
    {
        using var app = new TestApp { Model = new ScriptedModel(ScriptedModel.Call("request_transfer", Lamps), new HttpRequestException("gone"), "Hello.") };
        var chat = new Conversation("x");
        await Ask(app, chat, "Move 20 lamps");
        await Decide(app, chat, chat.Waiting!.RequestId, true);
        Assert.Contains("Look at Transfers", chat.Problem);
        await Ask(app, chat, "Are you there?");
        Assert.Null(chat.Problem);
        Assert.Equal(1, await Transfers(app));
    }

    [Fact]
    public async Task A_confirmed_request_still_has_to_pass_the_rules()
    {
        using var app = new TestApp { Model = new ScriptedModel(ScriptedModel.Call("request_transfer", new { itemNo = "LAMP", from = "Leeds", to = "Glasgow", quantity = 999 }), "Refused.") };
        var chat = new Conversation("x");
        await Ask(app, chat, "Move 999 lamps");
        await Decide(app, chat, chat.Waiting!.RequestId, true);
        Assert.Contains("only 50 free", AssistantService.Json(chat.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result));
        Assert.Equal(0, await Transfers(app));
    }

    [Fact]
    public async Task Warehouse_staff_only_see_their_own_warehouse_and_cannot_request()
    {
        var model = new ScriptedModel(ScriptedModel.Call("find_orders_at_risk"), "One.", ScriptedModel.Call("get_stock", new { item = "lamp" }), "Two.", ScriptedModel.Call("request_transfer", Lamps), "Three.");
        using var app = new TestApp { Model = model };
        var chat = new Conversation("x");
        foreach (var question in new[] { "What's at risk?", "Lamps?", "Move some" }) await Ask(app, chat, question, "leeds");

        var seen = string.Join(" ", chat.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => AssistantService.Json(r.Result)));
        Assert.Contains("SO-1005", seen);
        Assert.DoesNotContain("SO-1002", seen);
        Assert.DoesNotContain("Glasgow", seen);
        Assert.Contains("only covers Leeds", seen);
        Assert.All(model.ToolsOffered, t => Assert.DoesNotContain("request_transfer", t));
        Assert.Equal(0, await Transfers(app));
    }

    [Theory]
    [InlineData("planner", "SO-1002", "\"At risk\"")]
    [InlineData("planner", "SO-1001", "Can be fulfilled in time")]
    [InlineData("planner", "SO-1008", "Due after this week")]
    [InlineData("planner", "SO-0990", "Shipped")]
    [InlineData("leeds", "SO-1002", "can't look up that order")]
    [InlineData("leeds", "SO-9999", "can't look up that order")]
    public async Task One_order_can_be_looked_up_if_the_user_may_see_it(string user, string order, string expected)
    {
        using var app = new TestApp { Model = new ScriptedModel(ScriptedModel.Call("get_order", new { orderNo = order }), "Done.") };
        var chat = new Conversation("x");
        await Ask(app, chat, "What about this order?", user);
        var result = chat.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result;
        Assert.Contains(expected, result is JsonElement { ValueKind: JsonValueKind.String } text ? text.GetString() : AssistantService.Json(result));
    }

    [Fact]
    public async Task There_is_no_tool_for_approving()
    {
        var model = new ScriptedModel("Hello.");
        using var app = new TestApp { Model = model };
        await Ask(app, new Conversation("x"), "Hello", "manager");
        Assert.Equal(["find_orders_at_risk", "get_order", "get_stock", "search_policies", "request_transfer"], model.ToolsOffered.Single());
    }

    [Fact]
    public async Task The_page_asks_for_confirmation()
    {
        using var app = new TestApp { Model = new ScriptedModel(ScriptedModel.Call("request_transfer", Lamps), "Requested.") };
        var planner = await app.SignedInAs("planner");
        await TestApp.Post(planner, "/assistant", "/assistant/ask", new() { ["question"] = "Move 20 lamps" });
        var html = await planner.GetStringAsync("/assistant");
        Assert.Contains("Request a transfer of 20 LAMP from Leeds to Glasgow?", html);
        // Somebody else can't see it or answer it
        var id = System.Text.RegularExpressions.Regex.Match(html, "requestId\" value=\"([^\"]+)").Groups[1].Value;
        var manager = await app.SignedInAs("manager");
        await TestApp.Post(manager, "/assistant", "/assistant/decide", new() { ["requestId"] = id, ["approved"] = "true" });
        Assert.Equal(0, await Transfers(app));
        await TestApp.Post(planner, "/assistant", "/assistant/decide", new() { ["requestId"] = id, ["approved"] = "true" });
        Assert.Equal(1, await Transfers(app));
    }

    [Fact]
    public async Task Without_a_model_the_rest_still_works()
    {
        using var app = new TestApp();
        var planner = await app.SignedInAs("planner");
        Assert.Contains("set up", await planner.GetStringAsync("/assistant"));
        Assert.Contains("SO-1002", await planner.GetStringAsync("/"));
    }
}
