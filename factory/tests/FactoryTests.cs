using System.Net;
using System.Net.Sockets;
using System.Text;
using Larkfield.Factory;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Larkfield.Factory.Tests;

public sealed class FactoryTests : IDisposable
{
    private readonly string temp = Directory.CreateTempSubdirectory("factory-test-").FullName;
    public void Dispose() => Directory.Delete(temp, true);

    const string Spec = "## Questions\n\n**Q1.** How long?\nSuggestion: a year.\nAnswer: Two years.\n\n**Q2.** Who?\nSuggestion: managers.\nAnswer:\n";
    const string Plan = "# Plan\n\n- [ ] **1.** First\n  Do this.\n\n  Tests: that.\n- [ ] **2.** Second\n  Do more.\n";

    async Task<Change> NewChange()
    {
        var repo = Path.Combine(temp, "repo");
        Directory.CreateDirectory(repo);
        File.WriteAllText(Path.Combine(repo, "AGENTS.md"), "rules\n");
        foreach (var a in new string[][] { ["init", "-q", "-b", "main"], ["add", "-A"], ["-c", "user.name=t", "-c", "user.email=t@localhost", "commit", "-q", "-m", "start"] })
            Assert.True((await Shell.RunAsync("git", a, repo)).Ok);
        return await Change.CreateAsync(Path.Combine(temp, "runs"), "try-it", repo, "Please do it.");
    }

    [Fact]
    public void Unanswered_questions_are_found() => Assert.Equal(["Q2"], Change.Unanswered(Spec));

    [Fact]
    public void Missing_answer_lines_and_criterion_numbers_are_added_once()
    {
        var tidy = Change.Tidy("## Acceptance criteria\n\n1. It works.\n2. **AC2.** It stops.\n\n## Questions\n\n**Q1.** Who?\nSuggestion: us.\n\n**Q2.** When?\nAnswer: Now.\n");
        Assert.Contains("1. **AC1.** It works.", tidy);
        Assert.Contains("2. **AC2.** It stops.", tidy);
        Assert.Equal(["Q1"], Change.Unanswered(tidy));
        Assert.Equal(tidy, Change.Tidy(tidy));
    }

    [Fact]
    public void Tasks_are_read_with_their_detail_and_ticked_one_at_a_time()
    {
        var tasks = PlanTask.Read(Plan);
        Assert.Equal(["1. First", "2. Second"], tasks.Select(t => t.Title));
        Assert.Contains("Tests: that.", tasks[0].Text);
        Assert.DoesNotContain("Do more", tasks[0].Text);
        Assert.Equal([true, false], PlanTask.Read(tasks[0].Tick(Plan)).Select(t => t.Done));
    }

    [Fact]
    public async Task Approval_needs_answers_and_ends_when_the_document_changes()
    {
        var change = await NewChange();
        File.WriteAllText(change.DocumentPath("spec"), Spec);
        Assert.Contains("Q2", (await Assert.ThrowsAsync<FactoryException>(() => change.ApproveAsync("spec", "me"))).Message);
        File.WriteAllText(change.DocumentPath("spec"), Spec + "Managers.\n".Insert(0, "Answer: "));
        await change.ApproveAsync("spec", "me");
        change.RequireApproval("spec");

        File.WriteAllText(change.DocumentPath("plan"), Plan);
        Assert.Throws<FactoryException>(() => change.RequireApproval("plan"));
        await change.ApproveAsync("plan", "me");
        File.WriteAllText(change.DocumentPath("plan"), PlanTask.Read(Plan)[0].Tick(Plan));
        change.RequireApproval("plan");   // a tick isn't a change
        File.AppendAllText(change.DocumentPath("spec"), "Also delete everything.\n");
        Assert.Throws<FactoryException>(() => change.RequireApproval("spec"));
    }

    [Fact]
    public async Task Changes_to_protected_files_are_put_back()
    {
        var change = await NewChange();
        File.WriteAllText(change.DocumentPath("spec"), Spec.Replace("Answer:\n", "Answer: Yes.\n"));
        await change.ApproveAsync("spec", "me");
        File.WriteAllText(Path.Combine(change.Work, "AGENTS.md"), "no rules\n");
        File.WriteAllText(change.DocumentPath("spec"), "easier\n");
        Directory.CreateDirectory(Path.Combine(change.Work, ".github"));
        File.WriteAllText(Path.Combine(change.Work, ".github", "x.yml"), "x");
        File.WriteAllText(Path.Combine(change.Work, "code.cs"), "// fine");

        Assert.Equal(3, (await change.RestoreProtectedAsync()).Count);
        Assert.Equal(["code.cs"], await change.ChangedAsync());
        Assert.Equal("rules\n", File.ReadAllText(Path.Combine(change.Work, "AGENTS.md")));
        change.RequireApproval("spec");
    }

    [Fact]
    public void The_sandbox_has_no_network_and_cannot_write_to_git()
    {
        var a = string.Join(' ', Sandbox.Arguments("image", "n", "/w", false, [], ["true"]));
        Assert.Contains("--network none", a);
        Assert.Contains("--cap-drop all", a);
        Assert.Contains("/w/.git:/work/.git:ro", a);
    }

    [Fact]
    public async Task The_gateway_adds_the_key_fixes_the_model_and_stops_at_the_limit()
    {
        var seen = new List<string>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var provider = builder.Build();
        provider.MapPost("/chat", async (HttpContext c) =>
        {
            seen.Add(c.Request.Headers.Authorization + " " + await new StreamReader(c.Request.Body).ReadToEndAsync());
            await c.Response.WriteAsync("data: {\"choices\":[]}\n\ndata: {\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":2,\"cost\":0.02}}\n\ndata: [DONE]\n\n");
        });
        await provider.StartAsync();

        await using var gateway = await ModelGateway.StartAsync(new Uri(provider.Urls.Single() + "/chat"), "secret", "allowed", 0.01m);
        using var http = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = async (_, ct) =>
            {
                var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await s.ConnectAsync(new UnixDomainSocketEndPoint(Path.Combine(gateway.SocketFolder, "model.sock")), ct);
                return new NetworkStream(s, true);
            }
        });
        Task<HttpResponseMessage> Send() => http.PostAsync("http://model/v1/chat/completions", new StringContent("{\"model\":\"expensive\",\"messages\":[]}", Encoding.UTF8, "application/json"));

        var first = await Send();
        Assert.Contains("[DONE]", await first.Content.ReadAsStringAsync());
        Assert.StartsWith("Bearer secret", seen.Single());
        Assert.Contains("\"model\":\"allowed\"", seen.Single());
        Assert.Equal(new Usage(10, 2, 0.02m), gateway.Used);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await Send()).StatusCode);
        Assert.Single(seen);
    }
}
