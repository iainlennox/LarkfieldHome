using System.Text.RegularExpressions;

namespace Larkfield.Web.Assistant;

public record PolicyPassage(string Document, string Text);

/// <summary>Finds paragraphs that share words with the question. Enough for a handful of documents.</summary>
public partial class PolicySearch(IWebHostEnvironment environment)
{
    private static readonly HashSet<string> Common = ["the", "and", "for", "can", "what", "does", "about", "with", "are", "our", "from", "that", "this", "their", "have", "how", "you"];

    private readonly Lazy<List<PolicyPassage>> passages = new(() =>
        Directory.GetFiles(Path.Combine(environment.ContentRootPath, "Policies"), "*.md").Order().SelectMany(file =>
        {
            var parts = File.ReadAllText(file).ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return parts.Skip(1).Select(p => new PolicyPassage(parts[0].TrimStart('#', ' '), p));
        }).ToList());

    public List<PolicyPassage> Find(string query)
    {
        var words = Words(query);
        return passages.Value
            .Select(p => (Passage: p, Score: Words(p.Document + " " + p.Text).Count(words.Contains)))
            .Where(p => p.Score > 0).OrderByDescending(p => p.Score).Take(4).Select(p => p.Passage).ToList();
    }

    private static HashSet<string> Words(string text) =>
        Word().Matches(text.ToLowerInvariant()).Select(m => m.Value.TrimEnd('s')).Where(w => w.Length > 2 && !Common.Contains(w)).ToHashSet();

    [GeneratedRegex("[a-z]+")] private static partial Regex Word();
}
