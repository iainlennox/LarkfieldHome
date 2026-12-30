using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Larkfield.Factory;

public record Entry(DateTime At, string Step, string Detail, bool Ok, double Seconds = 0, long Input = 0, long Output = 0, decimal Cost = 0);
public record Approval(string Hash, string By, DateTime At);
public record Verified(string Commit, bool Passed, List<string> FailedBehaviour);

public class State
{
    public required string Name { get; init; }
    public required string Base { get; init; }
    public Dictionary<string, Approval> Approvals { get; init; } = [];
    public List<string> Notes { get; init; } = [];
    public Verified? LastCheck { get; set; }
    public List<Entry> History { get; init; } = [];
}

/// <summary>One change on its own branch, in its own clone. The original repository isn't touched until the change is accepted.</summary>
public class Change
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    public static readonly string[] Protected = ["AGENTS.md", "docs/changes/", "factory/", ".github/", ".noah/", ".gitattributes"];

    public string Folder { get; }
    public string Work => Path.Combine(Folder, "work");
    public string Logs => Path.Combine(Folder, "logs");
    public State State { get; }
    public string Documents => Path.Combine(Work, "docs", "changes", State.Name);
    public string DocumentPath(string document) => Path.Combine(Documents, document + ".md");

    private Change(string folder, State state) { Folder = folder; State = state; }

    public static async Task<Change> CreateAsync(string root, string name, string repository, string request)
    {
        if (!Regex.IsMatch(name, "^[a-z0-9]+(-[a-z0-9]+)*$")) throw new FactoryException("Use lower-case words joined by hyphens for the name.");
        var folder = Path.Combine(root, name);
        if (Directory.Exists(folder)) throw new FactoryException($"{folder} already exists.");
        Directory.CreateDirectory(Path.Combine(folder, "logs"));
        var clone = await Shell.RunAsync("git", ["clone", "-q", "--no-hardlinks", "--branch", "main", repository, Path.Combine(folder, "work")]);
        if (!clone.Ok) throw new FactoryException(clone.Output);
        var change = new Change(folder, new State { Name = name, Base = (await GitInAsync(Path.Combine(folder, "work"), "rev-parse", "HEAD")).Trim() });
        await change.GitAsync("switch", "-q", "-c", "change/" + name);
        await File.AppendAllTextAsync(Path.Combine(change.Work, ".git", "info", "exclude"), "\n.noah/\n");
        Directory.CreateDirectory(change.Documents);
        await File.WriteAllTextAsync(change.DocumentPath("request"), request.Trim() + "\n");
        change.Save();
        return change;
    }

    public static Change Open(string root, string name)
    {
        var file = Path.Combine(root, name, "state.json");
        if (!File.Exists(file)) throw new FactoryException($"There's no change called {name}.");
        return new(Path.Combine(root, name), JsonSerializer.Deserialize<State>(File.ReadAllText(file))!);
    }

    public void Save() => File.WriteAllText(Path.Combine(Folder, "state.json"), JsonSerializer.Serialize(State, Indented));
    public void Record(string step, string detail, bool ok, double seconds = 0, Usage? used = null)
    {
        State.History.Add(new(DateTime.UtcNow, step, detail, ok, Math.Round(seconds, 1), used?.Input ?? 0, used?.Output ?? 0, used?.Cost ?? 0));
        Save();
    }

    public Task<string> GitAsync(params string[] arguments) => GitInAsync(Work, arguments);
    private static async Task<string> GitInAsync(string work, params string[] arguments)
    {
        // Hooks are never run, because generated code shouldn't be able to run anything outside the sandbox
        var result = await Shell.RunAsync("git", ["-c", "core.hooksPath=/dev/null", "-c", "core.quotePath=false", .. arguments], work);
        return result.Ok ? result.Output : throw new FactoryException($"git {arguments[0]}: {result.Output}");
    }

    public Task CommitAsync(string message) => CommitAsync(message, "-A");
    private async Task CommitAsync(string message, string what)
    {
        await GitAsync("add", what);
        await GitAsync("-c", "user.name=Larkfield Factory", "-c", "user.email=factory@localhost", "commit", "-q", "-m", message);
    }

    public async Task<List<string>> ChangedAsync() =>
        (await GitAsync("status", "--porcelain", "--untracked-files=all", "--no-renames")).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[3..].Trim('"')).ToList();

    /// <summary>Puts back anything the builder isn't allowed to change, and says what it was.</summary>
    public async Task<List<string>> RestoreProtectedAsync()
    {
        var touched = (await ChangedAsync()).Where(p => Protected.Any(x => x.EndsWith('/') ? p.StartsWith(x) : p == x)).ToList();
        foreach (var path in touched)
        {
            var tracked = (await GitAsync("ls-files", "--", path)).Trim().Length > 0;
            if (tracked) await GitAsync("checkout", "-q", "HEAD", "--", path);
            else await GitAsync("clean", "-fdq", "--", path);
        }
        return touched;
    }

    /// <summary>Optional page addresses and field names that the acceptance checks rely on. Approved along with the plan.</summary>
    public string Interface => File.Exists(DocumentPath("interface")) ? File.ReadAllText(DocumentPath("interface")) : "";

    // ---- Approvals ----

    /// <summary>Ticking a box doesn't change the plan, so ticks are ignored.</summary>
    public string Hash(string document) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(DocumentPath(document)).Replace("- [x]", "- [ ]") + (document == "plan" ? Interface : ""))))[..16];

    public static List<string> Unanswered(string spec)
    {
        var open = new List<string>();
        foreach (Match m in Regex.Matches(spec, @"^\*\*(Q\d+)\.\*\*.*?(?=^\*\*Q\d+\.\*\*|^## |\z)", RegexOptions.Multiline | RegexOptions.Singleline))
            if (!Regex.IsMatch(m.Value, @"^Answer:[ \t]*\S", RegexOptions.Multiline)) open.Add(m.Groups[1].Value);
        return open;
    }

    /// <summary>Models sometimes leave out the empty answer lines and the criterion numbers, which the later steps rely on.</summary>
    public static string Tidy(string spec)
    {
        spec = spec.ReplaceLineEndings("\n");
        spec = Regex.Replace(spec, @"(?<=^## Acceptance criteria\n).*?(?=^## |\z)", m => Regex.Replace(m.Value, @"^(\d+)\. (?!\**AC)", "$1. **AC$1.** ", RegexOptions.Multiline), RegexOptions.Multiline | RegexOptions.Singleline);
        return Regex.Replace(spec, @"^\*\*Q\d+\.\*\*.*?(?=^\*\*Q\d+\.\*\*|^## |\z)",
            m => Regex.IsMatch(m.Value, @"^Answer:", RegexOptions.Multiline) ? m.Value : m.Value.TrimEnd() + "\nAnswer:\n\n", RegexOptions.Multiline | RegexOptions.Singleline);
    }

    public async Task ApproveAsync(string document, string by)
    {
        if (!File.Exists(DocumentPath(document))) throw new FactoryException($"There's no {document} to approve yet.");
        if (document == "plan") RequireApproval("spec");
        if (document == "spec" && Unanswered(File.ReadAllText(DocumentPath("spec"))) is { Count: > 0 } open)
            throw new FactoryException($"These questions still need answers: {string.Join(", ", open)}.");
        if (document == "plan" && PlanTask.Read(File.ReadAllText(DocumentPath("plan"))).Count == 0) throw new FactoryException("The plan has no tasks.");
        State.Approvals[document] = new(Hash(document), by, DateTime.UtcNow);
        Record("approve", $"{document}, by {by}", true);
        if ((await ChangedAsync()).Count > 0) await CommitAsync($"Approve the {document} for {State.Name}\n\nApproved by: {by}");
    }

    public void RequireApproval(string document)
    {
        if (!State.Approvals.TryGetValue(document, out var approval)) throw new FactoryException($"The {document} hasn't been approved.");
        if (approval.Hash != Hash(document)) throw new FactoryException($"The {document} has changed since it was approved. Approve it again.");
    }
}

public record PlanTask(int Line, string Title, string Text, bool Done)
{
    public static List<PlanTask> Read(string plan)
    {
        var lines = plan.ReplaceLineEndings("\n").Split('\n');
        var tasks = new List<PlanTask>();
        for (var i = 0; i < lines.Length; i++)
        {
            var match = Regex.Match(lines[i], @"^- \[( |x)\] (.+)$");
            if (!match.Success) continue;
            var detail = lines.Skip(i + 1).TakeWhile(l => l.Length == 0 || char.IsWhiteSpace(l[0]));
            tasks.Add(new(i, match.Groups[2].Value.Replace("*", "").Trim(), string.Join('\n', detail.Prepend(match.Groups[2].Value)).TrimEnd(), match.Groups[1].Value == "x"));
        }
        return tasks;
    }

    public string Tick(string plan)
    {
        var lines = plan.ReplaceLineEndings("\n").Split('\n');
        lines[Line] = lines[Line].Replace("- [ ]", "- [x]");
        return string.Join('\n', lines);
    }
}

public class FactoryException(string message) : Exception(message);
