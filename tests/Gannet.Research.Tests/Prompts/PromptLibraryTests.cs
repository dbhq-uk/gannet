using Gannet.Research.Prompts;

namespace Gannet.Research.Tests.Prompts;

public sealed class PromptLibraryTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "gannet-prompts-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, true);
        }
    }

    private static Dictionary<string, object?> AllValues() => new()
    {
        ["question"] = "Q",
        ["today"] = "21 October 2026",
        ["max_queries"] = 3,
        ["max_sections"] = 4,
        ["max_searches"] = 3,
        ["max_pages"] = 6,
        ["objectives"] = "- O",
        ["queries"] = "- q",
        ["title"] = "T",
        ["url"] = "https://x.example/",
        ["text"] = "body",
        ["searches"] = "- q",
        ["findings"] = "[S1] T\n- f",
        ["section"] = "Intro",
        ["min_words"] = 200,
        ["other_sections"] = "None",
    };

    [Theory]
    [InlineData("planner", "You are gannet's planner.")]
    [InlineData("searcher", "You are gannet's searcher.")]
    [InlineData("extractor", "You are gannet's extractor.")]
    [InlineData("gap-checker", "You are gannet's gap checker.")]
    [InlineData("writer", "You are gannet's writer.")]
    public void Built_in_prompts_start_with_their_role(string name, string start)
    {
        var prompt = new PromptLibrary(null).Render(name, AllValues());
        Assert.StartsWith(start, prompt.System, StringComparison.Ordinal);
        Assert.DoesNotContain("{{", prompt.System + prompt.User, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(prompt.User));
    }

    [Fact]
    public void Names_lists_the_five_prompts()
    {
        Assert.Equal(["planner", "searcher", "extractor", "gap-checker", "writer"], PromptLibrary.Names);
    }

    [Fact]
    public void Prompts_use_plain_hyphens_never_em_or_en_dashes()
    {
        var library = new PromptLibrary(null);
        foreach (var name in PromptLibrary.Names)
        {
            var prompt = library.Render(name, AllValues());
            Assert.DoesNotContain('\u2014', prompt.System + prompt.User);
            Assert.DoesNotContain('\u2013', prompt.System + prompt.User);
        }
    }

    [Fact]
    public void Missing_value_is_an_error_naming_the_placeholder()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new PromptLibrary(null).Render("planner", new Dictionary<string, object?> { ["question"] = "Q" }));
        Assert.Contains("{{today}}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_that_looks_like_a_placeholder_is_inserted_as_it_is()
    {
        // Page text is untrusted: braces in it must neither fail the render nor be filled in from other values.
        var values = AllValues();
        values["text"] = "A template page says {{today}} and {{unknown}}.";
        var prompt = new PromptLibrary(null).Render("extractor", values);
        Assert.Contains("A template page says {{today}} and {{unknown}}.", prompt.User, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_holding_the_user_marker_does_not_move_the_split()
    {
        var values = AllValues();
        values["text"] = "before\n---user---\nafter";
        var prompt = new PromptLibrary(null).Render("extractor", values);
        Assert.StartsWith("You are gannet's extractor.", prompt.System, StringComparison.Ordinal);
        Assert.DoesNotContain("before", prompt.System, StringComparison.Ordinal);
        Assert.Contains("before\n---user---\nafter", prompt.User, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_in_the_override_directory_replaces_the_built_in_prompt()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "planner.md"), "You are gannet's planner. Custom {{question}}.\n---user---\nAsk: {{question}}");
        var prompt = new PromptLibrary(dir).Render("planner", new Dictionary<string, object?> { ["question"] = "why" });
        Assert.Equal("You are gannet's planner. Custom why.", prompt.System);
        Assert.Equal("Ask: why", prompt.User);
    }

    [Fact]
    public void An_override_directory_without_the_file_falls_back_to_the_built_in_prompt()
    {
        Directory.CreateDirectory(dir);
        var prompt = new PromptLibrary(dir).Render("writer", AllValues());
        Assert.StartsWith("You are gannet's writer.", prompt.System, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../planner")]
    [InlineData("..\\planner")]
    [InlineData("/etc/passwd")]
    [InlineData("planner.md")]
    [InlineData("secret")]
    [InlineData("")]
    public void A_name_that_is_not_a_known_prompt_is_refused_before_any_file_is_touched(string name)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "secret.md"), "You are gannet's planner.\n---user---\nx");
        Assert.Throws<ArgumentException>(() => new PromptLibrary(dir).Render(name, AllValues()));
    }

    [Fact]
    public void An_override_without_the_user_marker_is_an_error()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "planner.md"), "You are gannet's planner.");
        var error = Assert.Throws<InvalidOperationException>(() => new PromptLibrary(dir).Render("planner", AllValues()));
        Assert.Contains("---user---", error.Message, StringComparison.Ordinal);
    }
}
