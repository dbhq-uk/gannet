using System.Text.RegularExpressions;

namespace Gannet.Web.Tests.Ui;

public partial class StylesheetTests
{
    private static readonly string WebRoot = FindWebRoot();

    private static string FindWebRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Gannet.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir!.FullName, "src", "Gannet.Web", "wwwroot");
    }

    private static string Css() => File.ReadAllText(Path.Combine(WebRoot, "app.css"));

    [Fact]
    public void Every_colour_is_a_token_so_no_raw_colour_follows_the_token_block()
    {
        var css = Css();
        var tokens = css.IndexOf("--c-canvas", StringComparison.Ordinal);
        Assert.True(tokens >= 0, "the design's tokens are defined");
        var end = css.IndexOf('}', tokens);

        var rest = css[(end + 1)..];
        Assert.DoesNotMatch(RawColour(), rest);
    }

    [Fact]
    public void The_gutter_note_selectors_that_hide_a_summary_reach_only_the_notes_own_drawer_not_the_more_disclosure()
    {
        var css = Css();

        Assert.DoesNotContain(".gnote details", css, StringComparison.Ordinal);
        Assert.Contains(".gnote .ni .h .tt { overflow: hidden; text-overflow: ellipsis", css, StringComparison.Ordinal);
    }

    [Fact]
    public void The_design_tokens_have_the_design_values()
    {
        var css = Css();

        foreach (var token in new[] { "--c-canvas: #0b1424", "--c-panel: #111d33", "--c-rule: #22344f", "--c-ctl: #7388ab", "--c-muted: #92a5c6", "--c-green: #48bb78" })
        {
            Assert.Contains(token, css, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_file_the_stylesheet_names_is_served()
    {
        var urls = Regex.Matches(Css(), @"url\(\s*['""]?([^'"")]+)['""]?\s*\)").Select(m => m.Groups[1].Value).Where(u => !u.StartsWith("data:", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(urls);
        foreach (var url in urls)
        {
            Assert.True(File.Exists(Path.Combine(WebRoot, url)), $"{url} is missing from wwwroot");
        }
    }

    [Fact]
    public void Every_font_size_and_spacing_value_is_a_token_so_no_literal_px_follows_the_token_block()
    {
        // Allowed outside :root: 1px borders, outline widths and media-query breakpoints. None of them sit in these properties.
        var css = Css();
        var rest = css[(css.IndexOf("--tblr-body-bg", StringComparison.Ordinal))..];
        var literal = SizeOrSpacing().Matches(rest).Where(m => LiteralPx().IsMatch(m.Groups[2].Value) && !IsHairline(m)).Select(m => m.Value.Trim()).ToList();
        Assert.True(literal.Count == 0, "literal px outside the tokens (sizes, spacing and grid tracks): " + string.Join(" | ", literal.Take(10)));
    }

    [Fact]
    public void A_live_region_is_never_taken_out_of_the_accessibility_tree()
    {
        // A role=status element with display: none or visibility: hidden is not in the tree, so text that arrives in it may not be announced.
        Assert.DoesNotMatch(CheckResultHidden(), Css());
    }

    [Fact]
    public void The_announcer_uses_the_visually_hidden_class_and_no_media_query_hides_it_or_its_ancestors()
    {
        var css = Css();
        var sr = Regex.Match(css, @"(?m)^\.sr\s*\{[^}]*\}").Value;
        Assert.NotEmpty(sr);
        Assert.DoesNotMatch(@"display:\s*none|visibility:\s*hidden", sr);

        // The announcer (class "sr live-announcer") sits in section.chat-columns, in the page content, in the shell.
        var ancestors = new[] { "sr", "live-announcer", "chat-columns", "page", "shell", "main", "body", "html" };
        foreach (var media in MediaBlocks(css))
        {
            foreach (Match rule in Regex.Matches(media, @"([^{}]+)\{([^{}]*)\}"))
            {
                if (!Regex.IsMatch(rule.Groups[2].Value, @"display:\s*none|visibility:\s*hidden"))
                {
                    continue;
                }

                foreach (var selector in rule.Groups[1].Value.Split(','))
                {
                    var last = selector.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Last();
                    Assert.DoesNotContain(last.TrimStart('.', '#'), ancestors);
                }
            }
        }
    }

    [Fact]
    public void Copied_is_not_green()
    {
        var rule = Regex.Match(Css(), @"\.copy-state\s*\{[^}]*\}").Value;
        Assert.NotEmpty(rule);
        Assert.DoesNotContain("--c-green", rule, StringComparison.Ordinal);
        Assert.Contains("--c-silver", rule, StringComparison.Ordinal);
        Assert.Contains("--c-red", Regex.Match(Css(), @"\.copy-state\.bad\s*\{[^}]*\}").Value, StringComparison.Ordinal);
    }

    [Fact]
    public void Muted_text_has_a_contrast_of_at_least_4_5_on_every_background_it_sits_on()
    {
        var muted = Token("--c-muted");
        foreach (var background in new[] { "--c-canvas", "--c-panel", "--c-media", "--c-hover", "--c-current" })
        {
            var ratio = Contrast(muted, Token(background));
            Assert.True(ratio >= 4.5, $"--c-muted on {background} is {ratio:0.00}:1");
        }
    }

    [Fact]
    public void The_chip_token_and_the_design_exception_agree()
    {
        var chip = Regex.Match(Css(), @"--chip-height:\s*(\d+)px").Groups[1].Value;
        var narrow = Regex.Match(Css(), @"--chip-height-narrow:\s*(\d+)px").Groups[1].Value;
        Assert.NotEmpty(chip);
        var design = File.ReadAllText(Path.Combine(WebRoot, "..", "..", "..", "docs", "design.md"));
        var targets = Regex.Match(design, @"\*\*Exception: the kind chips are (\d+)px high\*\*.*?(?=\n- \*\*Scroll)", RegexOptions.Singleline);
        Assert.True(targets.Success, "design.md names the chip exception");
        Assert.Equal(chip, targets.Groups[1].Value);
        Assert.Contains("2.5.8", targets.Value, StringComparison.Ordinal);
        Assert.Contains($"{narrow}px", targets.Value, StringComparison.Ordinal);
        Assert.True(int.Parse(chip, System.Globalization.CultureInfo.InvariantCulture) >= 24, "WCAG 2.5.8 needs 24px");
    }

    private static string Token(string name) => Regex.Match(Css(), Regex.Escape(name) + @":\s*(#[0-9a-fA-F]{6})").Groups[1].Value;

    private static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int at)
        {
            var c = Convert.ToInt32(hex.Substring(at, 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(1)) + (0.7152 * Channel(3)) + (0.0722 * Channel(5));
    }

    private static IEnumerable<string> MediaBlocks(string css)
    {
        for (var at = css.IndexOf("@media", StringComparison.Ordinal); at >= 0; at = css.IndexOf("@media", at + 1, StringComparison.Ordinal))
        {
            var open = css.IndexOf('{', at);
            var depth = 0;
            var i = open;
            do
            {
                depth += css[i] == '{' ? 1 : css[i] == '}' ? -1 : 0;
                i++;
            }
            while (depth > 0 && i < css.Length);
            yield return css[(open + 1)..(i - 1)];
        }
    }

    [Fact]
    public void The_runs_and_services_pages_use_the_full_content_width_like_the_run_page()
    {
        var rule = Regex.Match(Css(), @"\.history, \.services\s*\{[^}]*\}").Value;
        Assert.NotEmpty(rule);
        Assert.DoesNotContain("max-width", rule, StringComparison.Ordinal);
    }

    [Fact]
    public void The_owner_cell_stays_a_table_cell()
    {
        var rule = Regex.Match(Css(), @"\.runs-table \.owner\s*\{[^}]*\}").Value;
        Assert.NotEmpty(rule);
        Assert.DoesNotContain("display", rule, StringComparison.Ordinal);
    }

    [Fact]
    public void Focus_and_reduced_motion_are_handled()
    {
        var css = Css();

        Assert.Contains(":focus-visible", css, StringComparison.Ordinal);
        Assert.Contains("prefers-reduced-motion: reduce", css, StringComparison.Ordinal);
    }

    /// <summary>A 1px height is a rule or a clipped box, like a 1px border, so it stays literal. Every other height is a token (0, 100vh and auto have no px).</summary>
    private static bool IsHairline(Match m) => m.Groups[1].Value is "height" or "min-height" && m.Groups[2].Value.Trim() == "1px";

    [GeneratedRegex(@"\.check-result[^{]*\{[^}]*(?:display:\s*none|visibility:\s*hidden)")]
    private static partial Regex CheckResultHidden();

    [GeneratedRegex(@"(?<![\w-])((?:padding|margin|gap|row-gap|column-gap)(?:-[a-z]+)?|font-size|min-height|height|grid-template-columns|grid-template-rows|grid-auto-columns|grid-auto-rows)\s*:\s*([^;}]*)")]
    private static partial Regex SizeOrSpacing();

    [GeneratedRegex(@"(?<![\w.-])-?\d+(?:\.\d+)?px")]
    private static partial Regex LiteralPx();

    [GeneratedRegex(@"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(")]
    private static partial Regex RawColour();
}
