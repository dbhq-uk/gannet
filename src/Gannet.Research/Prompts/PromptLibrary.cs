using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Gannet.Research.Prompts;

public sealed record Prompt(string System, string User);

/// <summary>Built-in prompts, each replaceable by a file of the same name in the override directory.</summary>
public sealed partial class PromptLibrary(string? overrideDirectory)
{
    public static readonly IReadOnlyList<string> Names = ["planner", "searcher", "extractor", "gap-checker", "writer"];

    // What each prompt may use, and what it cannot work without. An override is checked against these when it is
    // loaded, so a typo fails at once with a clear message instead of in the middle of a run.
    private static readonly Dictionary<string, (string[] Allowed, string[] Required)> Placeholders = new(StringComparer.Ordinal)
    {
        ["planner"] = (["today", "max_queries", "max_sections", "question"], ["question"]),
        ["searcher"] = (["max_searches", "max_pages", "question", "objectives", "queries"], ["question"]),
        ["extractor"] = (["question", "title", "url", "text"], ["question", "text"]),
        ["gap-checker"] = (["max_queries", "question", "objectives", "searches", "findings"], ["question", "findings"]),
        ["writer"] = (["section", "min_words", "question", "other_sections", "findings"], ["question", "findings", "section"]),
    };

    private const string UserMarker = "\n---user---\n";

    private readonly ConcurrentDictionary<string, (string System, string User)> cache = new(StringComparer.Ordinal);

    [GeneratedRegex(@"\{\{[A-Za-z0-9_]+\}\}")]
    private static partial Regex Placeholder();

    public Prompt Render(string name, IReadOnlyDictionary<string, object?> values)
    {
        var (system, user) = cache.GetOrAdd(name, Load);
        string? missing = null;
        var renderedSystem = Fill(system, values, ref missing);
        var renderedUser = Fill(user, values, ref missing);
        if (missing is not null)
        {
            throw new InvalidOperationException($"Prompt '{name}' uses {missing}, which gannet did not supply.");
        }

        return new Prompt(renderedSystem.Trim(), renderedUser.Trim());
    }

    // One pass over the template, so a value (page text, say) is never scanned again: braces in it are kept as they
    // are and can neither fail the render nor be filled in from another value.
    private static string Fill(string template, IReadOnlyDictionary<string, object?> values, ref string? missing)
    {
        string? firstMissing = missing;
        var filled = Placeholder().Replace(template, match =>
        {
            if (values.TryGetValue(match.Value[2..^2], out var value))
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            }

            firstMissing ??= match.Value;
            return match.Value;
        });
        missing = firstMissing;
        return filled;
    }

    private (string System, string User) Load(string name)
    {
        // The name is checked against the known list first, so it can never be used to reach another file.
        if (!Names.Contains(name, StringComparer.Ordinal))
        {
            throw new ArgumentException($"Unknown prompt '{name}'.", nameof(name));
        }

        var (text, source) = ReadText(name);
        // Split the template, not the rendered text: a value holding the marker must not move the split.
        var split = text.IndexOf(UserMarker, StringComparison.Ordinal);
        if (split < 0)
        {
            throw new InvalidOperationException($"Prompt '{name}' has no '---user---' line between its system and user parts.");
        }

        var system = text[..split];
        var user = text[(split + UserMarker.Length)..];
        Validate(name, source, system + "\n" + user);
        return (system, user);
    }

    private static void Validate(string name, string source, string template)
    {
        var (allowed, required) = Placeholders[name];
        var used = Placeholder().Matches(template).Select(m => m.Value[2..^2]).ToHashSet(StringComparer.Ordinal);
        var unknown = used.FirstOrDefault(u => !allowed.Contains(u, StringComparer.Ordinal));
        if (unknown is not null)
        {
            throw new InvalidOperationException(
                $"Prompt '{name}' ({source}) uses {{{{{unknown}}}}}, which gannet does not supply to it. It can use: {string.Join(", ", allowed.Select(a => "{{" + a + "}}"))}.");
        }

        var missing = required.FirstOrDefault(r => !used.Contains(r));
        if (missing is not null)
        {
            throw new InvalidOperationException($"Prompt '{name}' ({source}) must use {{{{{missing}}}}}, because the prompt cannot work without it.");
        }
    }

    private (string Text, string Source) ReadText(string name)
    {
        if (overrideDirectory is not null)
        {
            var file = Path.Combine(overrideDirectory, name + ".md");
            if (File.Exists(file))
            {
                return (File.ReadAllText(file).ReplaceLineEndings("\n"), $"override file {file}");
            }
        }

        using var stream = typeof(PromptLibrary).Assembly.GetManifestResourceStream($"Gannet.Research.Prompts.{name}.md")
            ?? throw new InvalidOperationException($"The built-in prompt '{name}' is missing from the assembly.");
        using var reader = new StreamReader(stream);
        return (reader.ReadToEnd().ReplaceLineEndings("\n"), "built in");
    }
}
