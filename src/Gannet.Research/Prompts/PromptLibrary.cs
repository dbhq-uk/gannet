using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Gannet.Research.Prompts;

public sealed record Prompt(string System, string User);

/// <summary>Built-in prompts, each replaceable by a file of the same name in the override directory.</summary>
public sealed partial class PromptLibrary(string? overrideDirectory)
{
    public static readonly IReadOnlyList<string> Names = ["planner", "searcher", "extractor", "gap-checker", "writer"];
    private const string UserMarker = "\n---user---\n";

    private readonly ConcurrentDictionary<string, (string System, string User)> cache = new(StringComparer.Ordinal);

    [GeneratedRegex(@"\{\{[a-z_]+\}\}")]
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

        var text = ReadText(name);
        // Split the template, not the rendered text: a value holding the marker must not move the split.
        var split = text.IndexOf(UserMarker, StringComparison.Ordinal);
        if (split < 0)
        {
            throw new InvalidOperationException($"Prompt '{name}' has no '---user---' line between its system and user parts.");
        }

        return (text[..split], text[(split + UserMarker.Length)..]);
    }

    private string ReadText(string name)
    {
        if (overrideDirectory is not null)
        {
            var file = Path.Combine(overrideDirectory, name + ".md");
            if (File.Exists(file))
            {
                return File.ReadAllText(file).ReplaceLineEndings("\n");
            }
        }

        using var stream = typeof(PromptLibrary).Assembly.GetManifestResourceStream($"Gannet.Research.Prompts.{name}.md")
            ?? throw new InvalidOperationException($"The built-in prompt '{name}' is missing from the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
