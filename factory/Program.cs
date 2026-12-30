// A small software factory for one repository. See README.md in this folder.
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Larkfield.Factory;

string Setting(string name, string otherwise) => Environment.GetEnvironmentVariable("FACTORY_" + name) is { Length: > 0 } v ? v : otherwise;
var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
var root = Setting("RUNS", Path.Combine(home, ".local", "share", "larkfield-factory"));
var image = Setting("IMAGE", "localhost/larkfield-builder");
var model = Setting("MODEL", "qwen/qwen4-35b-a3b");
var keyFile = Setting("KEY_FILE", Path.Combine(home, ".config", "larkfield", "openrouter-key"));
var limit = decimal.Parse(Setting("STEP_LIMIT_USD", "0.50"), System.Globalization.CultureInfo.InvariantCulture);
var attempts = int.Parse(Setting("ATTEMPTS", "3"));
var minutes = TimeSpan.FromMinutes(int.Parse(Setting("ATTEMPT_MINUTES", "20")));

try
{
    switch (args)
    {
        case ["spec", var name, var requestFile]: await SpecAsync(await Change.CreateAsync(root, name, Repository(), File.ReadAllText(requestFile))); break;
        case ["revise", var name]: await ReviseAsync(Change.Open(root, name)); break;
        case ["approve", var name, "spec" or "plan", ..]: await Change.Open(root, name).ApproveAsync(args[2], args.ElementAtOrDefault(3) ?? Environment.UserName); Console.WriteLine($"Approved the {args[2]}."); break;
        case ["plan", var name]: await PlanAsync(Change.Open(root, name)); break;
        case ["build", var name]: return await BuildAsync(Change.Open(root, name)) ? 0 : 1;
        case ["verify", var name, var checks]: return await VerifyAsync(Change.Open(root, name), Path.GetFullPath(checks)) ? 0 : 1;
        case ["repair", var name, ..]: return await RepairAsync(Change.Open(root, name), string.Join(' ', args.Skip(2))) ? 0 : 1;
        case ["accept", var name]: await AcceptAsync(Change.Open(root, name)); break;
        case ["status", var name]: Status(Change.Open(root, name)); break;
        default: Console.WriteLine("Commands: spec <name> <request.md> | revise <name> | approve <name> spec|plan [who] | plan <name> | build <name> | verify <name> <checks project> | repair <name> [note] | accept <name> | status <name>"); return 2;
    }
    return 0;
}
catch (FactoryException ex) { Console.Error.WriteLine(ex.Message); return 2; }

string Repository()
{
    var folder = new DirectoryInfo(Environment.CurrentDirectory);
    while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "LarkfieldHome.slnx"))) folder = folder.Parent;
    return folder?.FullName ?? throw new FactoryException("Run this inside the LarkfieldHome repository.");
}

string Prompt(string name) => File.ReadAllText(Path.Combine(Repository(), "factory", "prompts", name + ".md"));

// ---- Noah ----

async Task<(Result Result, string Answer, Usage Used, double Seconds)> AskNoahAsync(Change change, string step, string prompt, bool readOnly, string? output = null)
{
    if (!File.Exists(keyFile)) throw new FactoryException($"There's no API key at {keyFile}.");
    var key = File.ReadAllText(keyFile).Trim();
    await using var gateway = await ModelGateway.StartAsync(new Uri("https://openrouter.ai/api/v1/chat/completions"), key, model, limit);
    var log = Path.Combine(change.Logs, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{step}");
    var input = log + ".prompt.md";
    await File.WriteAllTextAsync(input, prompt);

    var command = "socat TCP-LISTEN:8080,fork,reuseaddr,bind=127.0.0.1 UNIX-CONNECT:/run/model/model.sock & sleep 0.3; " +
        $"exec /opt/noah/noah --mode json --prompt-file /run/prompt.md --base-url http://127.0.0.1:8080 --api-key none --model {model} " +
        "--tree /tmp/session.json --max-tokens 16000 --context-window 200000 --max-iterations 120 --timeout 300";
    List<(string, string, bool)> mounts = [(gateway.SocketFolder, "/run/model", true), (input, "/run/prompt.md", false)];
    if (output is not null) mounts.Add((output, "/out", true));

    var watch = Stopwatch.StartNew();
    var result = await new Sandbox(image, change.Work).RunAsync(["sh", "-c", command], minutes, log + ".jsonl", readOnly, [.. mounts]);
    return (result, NoahOutput.FinalAnswer(result.Output), gateway.Used, watch.Elapsed.TotalSeconds);
}

async Task WriteDocumentAsync(Change change, string step, string document, string prompt)
{
    var output = Directory.CreateTempSubdirectory("larkfield-out-").FullName;
    try
    {
        var target = Path.Combine(output, document + ".md");
        if (File.Exists(change.DocumentPath(document))) File.Copy(change.DocumentPath(document), target);
        var before = File.Exists(target) ? File.ReadAllText(target) : "";
        var run = await AskNoahAsync(change, step, prompt, true, output);
        var ok = File.Exists(target) && new FileInfo(target).LinkTarget is null && File.ReadAllText(target) != before;
        change.Record(step, ok ? $"wrote the {document}" : "nothing was written", ok, run.Seconds, run.Used);
        if (!ok) throw new FactoryException($"Noah didn't write the {document}. See {change.Logs}. It said: {run.Answer}");
        File.WriteAllText(change.DocumentPath(document), document == "spec" ? Change.Tidy(File.ReadAllText(target)) : File.ReadAllText(target));
        Console.WriteLine($"Wrote {change.DocumentPath(document)} in {run.Seconds:0} s for ${run.Used.Cost:0.0000}.");
    }
    finally { Directory.Delete(output, true); }
}

async Task SpecAsync(Change change)
{
    await WriteDocumentAsync(change, "spec", "spec", Prompt("spec") + "\n\nThe request:\n\n" + File.ReadAllText(change.DocumentPath("request")));
    var open = Change.Unanswered(File.ReadAllText(change.DocumentPath("spec")));
    Console.WriteLine(open.Count == 0 ? "It has no open questions." : $"Answer {string.Join(", ", open)} in the file, then run revise, and approve it.");
}

async Task ReviseAsync(Change change)
{
    var before = Change.Unanswered(File.ReadAllText(change.DocumentPath("spec")));
    if (before.Count > 0) throw new FactoryException($"These questions still need answers: {string.Join(", ", before)}.");
    await WriteDocumentAsync(change, "revise", "spec", Prompt("revise"));
}

async Task PlanAsync(Change change)
{
    change.RequireApproval("spec");
    await WriteDocumentAsync(change, "plan", "plan", Prompt("plan").Replace("{name}", change.State.Name));
}

// ---- Building ----

async Task<bool> BuildAsync(Change change)
{
    change.RequireApproval("spec");
    change.RequireApproval("plan");
    while (PlanTask.Read(File.ReadAllText(change.DocumentPath("plan"))).FirstOrDefault(t => !t.Done) is { } task)
        if (!await DoTaskAsync(change, task.Title, task.Text, () => File.WriteAllText(change.DocumentPath("plan"), task.Tick(File.ReadAllText(change.DocumentPath("plan")))))) return false;
    Console.WriteLine("Every task is done. Next: verify.");
    return true;
}

async Task<bool> RepairAsync(Change change, string note)
{
    change.RequireApproval("spec");
    if (change.State.LastCheck is not { Passed: false } check) throw new FactoryException("There's no failed verification to repair.");
    // The builder is told what behaviour was wrong. It isn't shown the checks
    var text = "Correct these faults, found by using the finished application:\n" + string.Join('\n', check.FailedBehaviour.Select(b => "- " + b));
    // A person's help is recorded, so that it can be counted
    if (note.Trim().Length > 0)
    {
        text += "\n\nA person tried the application and adds:\n" + note.Trim();
        change.Record("intervention", note.Trim(), true);
    }
    return await DoTaskAsync(change, "Correct faults found in verification", text, () => { });
}

async Task<bool> DoTaskAsync(Change change, string title, string text, Action finish)
{
    if ((await change.ChangedAsync()).Count > 0) throw new FactoryException($"{change.Work} has uncommitted changes. Look at them before continuing.");
    var spec = File.ReadAllText(change.DocumentPath("spec"));
    var problem = "";
    for (var attempt = 1; attempt <= attempts; attempt++)
    {
        Console.WriteLine($"{title} (attempt {attempt})");
        var prompt = Prompt("task").Replace("{task}", text).Replace("{name}", change.State.Name)
            .Replace("{criteria}", Regex.Matches(spec, @"\bAC\d+\b").Select(m => m.Value).Distinct().Count().ToString())
            .Replace("{notes}", change.State.Notes.Count == 0 ? "None. This is the first task." : string.Join('\n', change.State.Notes.TakeLast(8)))
            .Replace("{interface}", change.Interface)
            .Replace("{rules}", File.ReadAllText(Path.Combine(change.Work, "AGENTS.md"))).Replace("{problem}", problem);
        var run = await AskNoahAsync(change, "build", prompt, false);
        var restored = await change.RestoreProtectedAsync();
        if (restored.Count > 0) change.Record("guard", "put back " + string.Join(", ", restored), false);

        if ((await change.ChangedAsync()).Count == 0)
        {
            change.Record("build", $"{title}: no files changed", false, run.Seconds, run.Used);
            problem = "\nThe last attempt changed no files. Make the change this time.";
            continue;
        }
        var watch = Stopwatch.StartNew();
        var check = await TestAsync(change);
        change.Record("build", $"{title}: attempt {attempt}{(run.Result.TimedOut ? ", ran out of time" : "")}, {(check.Ok ? "tests passed" : "tests failed")}", check.Ok, run.Seconds, run.Used);
        change.Record("test", title, check.Ok, watch.Elapsed.TotalSeconds);
        Console.WriteLine($"  {run.Seconds:0} s, ${run.Used.Cost:0.0000}, {(check.Ok ? "tests passed" : "tests failed")}");
        if (check.Ok)
        {
            finish();
            change.State.Notes.Add($"- {title}: {Regex.Replace(run.Answer, @"\s+", " ")[..Math.Min(500, Regex.Replace(run.Answer, @"\s+", " ").Length)]}");
            await change.CommitAsync($"{Regex.Replace(title, @"^\d+\.\s*", "")}\n\nChange: {change.State.Name}\nBuilt by: Noah with {model}, attempt {attempt}");
            change.Save();
            return true;
        }
        problem = "\nAn earlier attempt at this task is already in the working folder, but `dotnet test` failed. Find the cause and correct it:\n\n" + Useful(check.Output);
    }
    Console.WriteLine($"Stopped after {attempts} attempts. The unfinished work is in {change.Work}.");
    change.Record("stop", title, false);
    return false;
}

Task<Result> TestAsync(Change change) => new Sandbox(image, change.Work).RunAsync(["dotnet", "test"], TimeSpan.FromMinutes(6));

static string Useful(string output)
{
    var lines = output.Split('\n').Where(l => Regex.IsMatch(l, @"error|fail|assert|expected|actual|exception|not found|^\s+at Larkfield", RegexOptions.IgnoreCase)).Distinct().ToList();
    var text = string.Join('\n', lines.Count > 0 ? lines : output.Split('\n').TakeLast(40));
    return text.Length > 6000 ? text[..6000] : text;
}

// ---- Checking and accepting ----

async Task<bool> VerifyAsync(Change change, string checks)
{
    if (checks.StartsWith(change.Work)) throw new FactoryException("The checks have to be kept outside the builder's folder.");
    if ((await change.ChangedAsync()).Count > 0) throw new FactoryException("There are uncommitted changes.");
    var commit = (await change.GitAsync("rev-parse", "HEAD")).Trim();
    var watch = Stopwatch.StartNew();
    var tests = await TestAsync(change);
    change.Record("verify", "unit tests", tests.Ok, watch.Elapsed.TotalSeconds);

    var results = new List<(string Name, bool Passed)>();
    if (tests.Ok)
    {
        watch.Restart();
        var trx = Directory.CreateTempSubdirectory("larkfield-trx-").FullName;
        try
        {
            using var modelFolder = new TemporaryFolder("larkfield-model-");
            await using var app = await new Sandbox(image, change.Work).StartAppAsync(modelFolder.Path, Path.Combine(change.Logs, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-app.log"));
            await Shell.RunAsync("dotnet", ["test", checks, "--logger", "trx;LogFileName=r.trx", "--results-directory", trx], limit: TimeSpan.FromMinutes(10),
                log: Path.Combine(change.Logs, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-checks.log"), environment: new Dictionary<string, string> { ["APP_URL"] = app.Url, ["MODEL_SOCKET"] = Path.Combine(modelFolder.Path, "model.sock") });
            if (File.Exists(Path.Combine(trx, "r.trx")))
                results = XDocument.Load(Path.Combine(trx, "r.trx")).Descendants().Where(e => e.Name.LocalName == "UnitTestResult")
                    .Select(e => ((string)e.Attribute("testName")!, (string?)e.Attribute("outcome") == "Passed")).OrderBy(r => r.Item1).ToList();
        }
        catch (InvalidOperationException ex) { results.Add((ex.Message, false)); }
        finally { Directory.Delete(trx, true); }
        if (results.Count == 0) throw new FactoryException($"No acceptance checks ran. See {change.Logs}.");
        change.Record("verify", $"acceptance checks, {results.Count(r => r.Passed)} of {results.Count} passed", results.All(r => r.Passed), watch.Elapsed.TotalSeconds);
    }
    var failed = tests.Ok ? results.Where(r => !r.Passed).Select(r => r.Name).ToList() : ["The unit tests fail."];
    change.State.LastCheck = new(commit, failed.Count == 0, failed);
    change.Save();

    var weakened = (await change.GitAsync("diff", "--numstat", change.State.Base, "HEAD", "--", "tests")).Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(l => l.Split('\t')).Where(p => p[1] != "0").Select(p => $"{p[2]} ({p[1]} lines removed or changed)").ToList();
    var report = new StringBuilder($"# Verification of {change.State.Name}\n\nCommit {commit[..10]}, from {change.State.Base[..10]}. {DateTime.UtcNow:d MMMM yyyy HH:mm} UTC.\n\n");
    report.AppendLine($"- Unit tests: {(tests.Ok ? "passed" : "FAILED")} ({Regex.Match(tests.Output, @"Total:\s*\d+").Value})");
    foreach (var r in results) report.AppendLine($"- {(r.Passed ? "Passed" : "FAILED")}: {r.Name}");
    report.AppendLine("\n## For the reviewer\n");
    report.AppendLine(weakened.Count == 0 ? "- No existing test was changed." : "- Existing tests were changed, so check why: " + string.Join(", ", weakened));
    if (change.State.History.Where(h => h.Step == "guard").ToList() is { Count: > 0 } guards) report.AppendLine("- The builder tried to change protected files: " + string.Join("; ", guards.Select(g => g.Detail)));
    report.AppendLine("\n```text\n" + (await change.GitAsync("diff", "--stat", change.State.Base, "HEAD")).TrimEnd() + "\n```");
    await File.WriteAllTextAsync(Path.Combine(change.Folder, "report.md"), report.ToString());
    Console.WriteLine(report);
    Console.WriteLine(failed.Count == 0 ? $"Ready for your review in {change.Work}." : "Not ready. Next: repair.");
    return failed.Count == 0;
}

async Task AcceptAsync(Change change)
{
    var commit = (await change.GitAsync("rev-parse", "HEAD")).Trim();
    if (change.State.LastCheck is not { Passed: true } check || check.Commit != commit || (await change.ChangedAsync()).Count > 0)
        throw new FactoryException("This exact version hasn't passed verification.");
    var fetch = await Shell.RunAsync("git", ["fetch", "-q", change.Work, $"change/{change.State.Name}:change/{change.State.Name}"], Repository());
    if (!fetch.Ok) throw new FactoryException(fetch.Output);
    change.Record("accept", commit, true);
    Console.WriteLine($"The branch change/{change.State.Name} is now in {Repository()}. Merge it when you're ready.");
}

void Status(Change change)
{
    foreach (var h in change.State.History) Console.WriteLine($"{h.At:dd MMM HH:mm} {(h.Ok ? "ok  " : "FAIL")} {h.Step,-8} {h.Seconds,6:0} s  ${h.Cost:0.0000}  {h.Detail}");
    Console.WriteLine($"Total: {TimeSpan.FromSeconds(change.State.History.Sum(h => h.Seconds)):h\\:mm\\:ss}, {change.State.History.Sum(h => h.Input):N0} tokens in, {change.State.History.Sum(h => h.Output):N0} out, ${change.State.History.Sum(h => h.Cost):0.0000}");
}

public static class NoahOutput
{
    /// <summary>The last model message in Noah's event stream.</summary>
    public static string FinalAnswer(string output)
    {
        foreach (var line in output.Split('\n').Reverse())
        {
            if (!line.StartsWith('{')) continue;
            try { if (JsonNode.Parse(line) is JsonObject o && (string?)(o["text"] ?? o["Text"]) is { Length: > 0 } text) return text.Trim(); }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { }
        }
        return "";
    }
}
