using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Gannet.Core.Configuration;
using Gannet.Web;
using Gannet.Web.Auth;

namespace Gannet.Web.Tests;

public class DocsTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Gannet.slnx")))
        {
            dir = dir.Parent;
        }

        return dir!.FullName;
    }

    private static string RepoFile(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative));

    /// <summary>Every scalar setting as a configuration path, with &lt;name&gt; standing for a dictionary key and 0 for a list index.</summary>
    private static IEnumerable<string> Paths(Type type, string prefix)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
        {
            var path = $"{prefix}:{property.Name}";
            var t = property.PropertyType;
            if (t == typeof(string) || t.IsValueType || Nullable.GetUnderlyingType(t) is not null || t == typeof(List<string>))
            {
                yield return path;
            }
            else if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            {
                foreach (var inner in Paths(t.GetGenericArguments()[1], $"{path}:<name>"))
                {
                    yield return inner;
                }
            }
            else if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            {
                foreach (var inner in Paths(t.GetGenericArguments()[0], $"{path}:0"))
                {
                    yield return inner;
                }
            }
            else
            {
                foreach (var inner in Paths(t, path))
                {
                    yield return inner;
                }
            }
        }
    }

    [Fact]
    public void Every_setting_is_in_the_configuration_reference()
    {
        var doc = RepoFile("docs/configuration.md");
        var paths = Paths(typeof(GannetOptions), "Gannet")
            .Concat(Paths(typeof(AuthOptions), "Gannet:Auth"))
            .Concat(Paths(typeof(EndpointOptions), "Gannet:Endpoints"))
            .Distinct()
            .ToList();

        var missing = paths.Where(p => !doc.Contains($"`{p}`", StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, "Not documented in docs/configuration.md: " + string.Join(", ", missing));
    }

    private static IEnumerable<string> DocFiles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Gannet.slnx")))
        {
            dir = dir.Parent;
        }

        // docs/design holds design notes and git-ignored vendored mockups, not documentation.
        var docs = Path.Combine(dir!.FullName, "docs");
        return Directory.EnumerateFiles(docs, "*.md", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(Path.Combine(docs, "design") + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(dir.FullName, f))
            .Append("README.md");
    }

    [Fact]
    public void Docs_never_describe_gannet_as_a_port_or_rewrite()
    {
        var files = DocFiles().ToList();
        Assert.Contains("docs/configuration.md", files.Select(f => f.Replace('\\', '/')));
        foreach (var file in files)
        {
            var text = RepoFile(file);
            foreach (var banned in new[] { "for .NET", "rewrite", "port of" })
            {
                Assert.False(text.Contains(banned, StringComparison.OrdinalIgnoreCase), $"{file} contains \"{banned}\"");
            }
        }
    }

    [Fact]
    public void Vendor_script_pins_a_sha512_for_each_of_its_four_packages()
    {
        var calls = RepoFile("scripts/vendor-tabler.sh").Split('\n')
            .Where(l => l.StartsWith("fetch @", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(4, calls.Count);
        foreach (var call in calls)
        {
            Assert.Matches(new Regex(@"^fetch @\S+ \S+ ""[^""]+"" sha512-[A-Za-z0-9+/]{86}==$"), call);
        }
    }

    private sealed record InventoryEntry(string Package, string Version, string Licence, List<string>? LicenceFiles);

    private static List<InventoryEntry> Inventory() =>
        JsonSerializer.Deserialize<List<InventoryEntry>>(
            RepoFile("docs/licence-inventory.json"),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    private static readonly string[] FrameworkPrefixes = ["Microsoft.NETCore.App", "Microsoft.AspNetCore.App"];

    [Fact]
    public void Every_production_package_reference_is_in_the_licence_inventory()
    {
        var inventory = Inventory().Select(e => e.Package).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var references = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), "*.csproj", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "<PackageReference\\s+Include=\"([^\"]+)\"").Select(m => m.Groups[1].Value))
            .Distinct()
            .ToList();

        Assert.NotEmpty(references);
        var missing = references.Where(r => !inventory.Contains(r)).ToList();
        Assert.True(missing.Count == 0, "Not in docs/licence-inventory.json: " + string.Join(", ", missing));
    }

    [Fact]
    public void Every_resolved_package_is_in_the_licence_inventory()
    {
        var inventory = Inventory().Select(e => $"{e.Package}/{e.Version}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var assets = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), "project.assets.json", SearchOption.AllDirectories).ToList();
        Assert.NotEmpty(assets);

        var resolved = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in assets)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var library in doc.RootElement.GetProperty("libraries").EnumerateObject())
            {
                if (library.Value.GetProperty("type").GetString() == "package"
                    && !FrameworkPrefixes.Any(p => library.Name.StartsWith(p, StringComparison.Ordinal)))
                {
                    resolved.Add(library.Name);
                }
            }
        }

        var missing = resolved.Where(r => !inventory.Contains(r)).ToList();
        Assert.True(missing.Count == 0, "Not in docs/licence-inventory.json (run scripts/licence-inventory.py): " + string.Join(", ", missing));
    }

    [Fact]
    public void The_notice_names_every_apache_package_and_nothing_outside_the_inventory()
    {
        var notice = RepoFile("THIRD-PARTY-NOTICES.md");
        var inventory = Inventory();

        foreach (var entry in inventory.Where(e => e.Licence == "Apache-2.0"))
        {
            Assert.Contains($"- {entry.Package} {entry.Version} (", notice);
        }

        var known = inventory.Select(e => $"{e.Package} {e.Version}").ToHashSet(StringComparer.Ordinal);
        foreach (Match line in Regex.Matches(notice, @"^- (\S+ \S+) \(", RegexOptions.Multiline))
        {
            Assert.True(known.Contains(line.Groups[1].Value), $"THIRD-PARTY-NOTICES.md names {line.Groups[1].Value}, which is not in the inventory");
        }
    }

    private static readonly Dictionary<string, string> LicenceSentinels = new()
    {
        ["Apache-2.0"] = "Apache License",
        ["MIT"] = "Permission is hereby granted, free of charge",
        ["BSD-2-Clause"] = "Redistribution and use in source and binary forms",
        ["BSD-3-Clause"] = "Neither the name of",
    };

    [Fact]
    public void Every_notice_bearing_entry_has_its_licence_text_and_the_notice_files_its_package_ships()
    {
        var root = RepoRoot();
        foreach (var entry in Inventory())
        {
            Assert.True(LicenceSentinels.TryGetValue(entry.Licence, out var sentinel), $"{entry.Package} has licence {entry.Licence}, which needs its text added to the generator");
            var files = entry.LicenceFiles ?? [];
            Assert.True(files.Count > 0, $"{entry.Package} {entry.Version} lists no licence file (run scripts/licence-inventory.py)");
            foreach (var file in files)
            {
                var path = Path.Combine(root, file);
                Assert.True(File.Exists(path), $"{entry.Package} lists {file}, which is not in the repository");
                Assert.False(string.IsNullOrWhiteSpace(File.ReadAllText(path)), $"{file} is empty");
            }

            var text = string.Concat(files.Select(f => File.ReadAllText(Path.Combine(root, f))));
            Assert.Contains(sentinel, text, StringComparison.Ordinal);
            // Each package's own copyright line is in the text that is shipped.
            var shared = File.ReadAllText(Path.Combine(root, files[0]));
            if (entry.Licence != "Apache-2.0")
            {
                Assert.Contains($"{entry.Package} {entry.Version}", shared, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Every_mit_and_bsd_package_has_a_copyright_line_taken_verbatim_from_its_shipped_or_saved_upstream_licence()
    {
        var root = RepoRoot();
        var header = new Regex(@"^(\S+ \S+) - \S+$");
        var statement = new Regex(@"^(Copyright\s+\S|\(c\)\s+\d|\u00a9)");
        var generated = new[] { "licences/MIT.txt", "licences/BSD-2-Clause.txt", "licences/BSD-3-Clause.txt" }
            .SelectMany(f => RepoFile(f).Split('\n').Select(l => l.TrimEnd('\r')))
            .ToList();

        foreach (var entry in Inventory().Where(e => e.Licence is "MIT" or "BSD-2-Clause" or "BSD-3-Clause"))
        {
            var at = generated.FindIndex(l => header.Match(l) is { Success: true } m && m.Groups[1].Value == $"{entry.Package} {entry.Version}");
            Assert.True(at >= 0, $"{entry.Package} {entry.Version} has no block in the generated licence files");
            var lines = generated.Skip(at + 1).TakeWhile(l => l.Length > 0).ToList();
            Assert.True(lines.Count > 0 && lines.All(statement.IsMatch), $"{entry.Package} {entry.Version}: its notice block has no copyright line, or holds a line that is not one");

            var sources = (entry.LicenceFiles ?? [])
                .Where(f => f.StartsWith("licences/packages/", StringComparison.Ordinal))
                .Select(f => File.ReadAllText(Path.Combine(root, f)).Split('\n').Select(l => l.Trim()).ToHashSet())
                .ToList();
            foreach (var line in lines)
            {
                Assert.True(sources.Any(set => set.Contains(line)), $"{entry.Package} {entry.Version}: \"{line}\" is not verbatim in its shipped or saved upstream licence");
            }
        }
    }

    [Fact]
    public void The_notices_never_present_an_apache_clause_or_a_template_as_a_copyright()
    {
        var notices = RepoFile("THIRD-PARTY-NOTICES.md");
        Assert.DoesNotContain("(c) You must", notices, StringComparison.Ordinal);
        Assert.DoesNotContain("[yyyy]", notices, StringComparison.Ordinal);
        Assert.DoesNotContain("copyright license to", notices, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_copyright_line_in_a_generated_licence_file_is_verbatim_in_that_packages_shipped_licence()
    {
        var root = RepoRoot();
        var inventory = Inventory().ToDictionary(e => $"{e.Package} {e.Version}", StringComparer.Ordinal);
        var header = new Regex(@"^(\S+ \S+) - \S+$");
        var copyright = new Regex(@"^(Copyright\s+\S|\(c\)\s|\u00a9)");
        var checkedLines = 0;

        foreach (var generated in new[] { "licences/MIT.txt", "licences/BSD-2-Clause.txt", "licences/BSD-3-Clause.txt" })
        {
            string? package = null;
            foreach (var line in RepoFile(generated).Split('\n').Select(l => l.TrimEnd('\r')))
            {
                var h = header.Match(line);
                if (h.Success && inventory.ContainsKey(h.Groups[1].Value))
                {
                    package = h.Groups[1].Value;
                    continue;
                }

                if (package is null || !copyright.IsMatch(line))
                {
                    continue;
                }

                var shipped = (inventory[package].LicenceFiles ?? [])
                    .Where(f => f.StartsWith("licences/packages/", StringComparison.Ordinal))
                    .Select(f => File.ReadAllText(Path.Combine(root, f)))
                    .ToList();
                Assert.True(
                    shipped.Any(text => text.Split('\n').Any(l => l.Trim() == line)),
                    $"{generated}: \"{line}\" for {package} is not a line of any licence or notice file that package ships");
                checkedLines++;
            }
        }

        Assert.True(checkedLines > 0, "no copyright line was checked; the generated file layout changed");
    }

    [Fact]
    public void Every_inventory_licence_file_is_tracked_by_git()
    {
        var root = RepoRoot();
        if (!Directory.Exists(Path.Combine(root, ".git")) && !File.Exists(Path.Combine(root, ".git")))
        {
            return;   // an exported source tree has no index to ask
        }

        var psi = new System.Diagnostics.ProcessStartInfo("git", ["-C", root, "ls-files", "-z"]) { RedirectStandardOutput = true };
        using var git = System.Diagnostics.Process.Start(psi)!;
        var tracked = git.StandardOutput.ReadToEnd().Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);

        var untracked = Inventory().SelectMany(e => e.LicenceFiles ?? []).Distinct().Where(f => !tracked.Contains(f)).ToList();
        Assert.True(untracked.Count == 0, "Licence files in the inventory that git does not track (check .gitignore):\n" + string.Join("\n", untracked));
    }

    [Fact]
    public void The_dockerfile_copies_the_licence_texts()
    {
        Assert.Matches(new Regex(@"COPY\s+--from=build\s+/src/licences\s+/app/licences"), RepoFile("Dockerfile"));
    }

    [Fact]
    public void The_dockerfile_copies_the_notice_next_to_the_licence()
    {
        var dockerfile = RepoFile("Dockerfile");
        Assert.Contains("THIRD-PARTY-NOTICES.md", dockerfile);
        Assert.Matches(new Regex(@"COPY\s+--from=build\s+/src/LICENSE\s+/src/THIRD-PARTY-NOTICES\.md\s+/app/"), dockerfile);
    }

    [Theory]
    [InlineData("docs/getting-started.md", "a run interrupted by the client closing is not resumed")]
    [InlineData("docs/architecture.md", "only from pages the run read, never from search snippets")]
    [InlineData("docs/services.md", "starts a real browser")]
    public void The_docs_state_the_behaviour_a_reader_would_not_guess(string file, string phrase)
    {
        var text = Regex.Replace(RepoFile(file), @"\s+", " ");
        Assert.Contains(phrase, text, StringComparison.Ordinal);
    }

    private const int WrapColumns = 78;

    private static bool IsLinkOrUrl(string line) =>
        line.Contains("http://", StringComparison.Ordinal) || line.Contains("https://", StringComparison.Ordinal) || line.Contains("](", StringComparison.Ordinal);

    /// <summary>The prose lines of a markdown file past the wrap: fenced code, tables, HTML, images and links are left alone.</summary>
    private static IEnumerable<string> LongMarkdownLines(string relative)
    {
        var fenced = false;
        var number = 0;
        foreach (var line in RepoFile(relative).Split('\n'))
        {
            number++;
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }

            if (fenced || line.Length <= WrapColumns || trimmed.StartsWith('|') || trimmed.StartsWith('<') || trimmed.StartsWith("!["))
            {
                continue;
            }

            if (!IsLinkOrUrl(line))
            {
                yield return $"{relative}:{number} ({line.Length} columns)";
            }
        }
    }

    /// <summary>The comment prose of a YAML file past the wrap: indented comment text (commands) and links are left alone.</summary>
    private static IEnumerable<string> LongYamlComments(string relative)
    {
        var number = 0;
        foreach (var line in RepoFile(relative).Split('\n'))
        {
            number++;
            var trimmed = line.TrimStart();
            if (line.Length <= WrapColumns || !trimmed.StartsWith("# ", StringComparison.Ordinal) || trimmed.StartsWith("#  ", StringComparison.Ordinal) || IsLinkOrUrl(line))
            {
                continue;
            }

            yield return $"{relative}:{number} ({line.Length} columns)";
        }
    }

    [Fact]
    public void Prose_lines_are_wrapped_at_78_columns()
    {
        var root = RepoRoot();
        var excluded = new[] { Path.Combine(root, "docs", "design") };
        var markdown = Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories)
            .Where(f => !excluded.Any(e => f.StartsWith(e + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Append("README.md")
            .Append("deploy/docker/README.md");

        var long_ = markdown.SelectMany(LongMarkdownLines)
            .Concat(new[] { "compose.yaml", "deploy/docker/compose.yaml" }.SelectMany(LongYamlComments))
            .ToList();

        Assert.True(long_.Count == 0, "Prose past 78 columns:\n" + string.Join("\n", long_));
    }

    [Fact]
    public void Every_published_image_reference_names_the_newest_release()
    {
        // A release changes the version in CHANGELOG.md and in every file that pulls the image, in the same pull
        // request. A file left on the old tag would run the old release without saying so.
        var newest = Regex.Match(RepoFile("CHANGELOG.md"), @"^## \[(\d+\.\d+\.\d+)\]", RegexOptions.Multiline);
        Assert.True(newest.Success, "CHANGELOG.md has no released version heading");

        var files = new[]
        {
            "compose.yaml", "compose.build.yaml", "deploy/docker/compose.yaml", "deploy/docker/compose.build.yaml",
            "README.md", "docs/getting-started.md", "deploy/docker/README.md",
        };
        var references = files
            .SelectMany(f => Regex.Matches(RepoFile(f), @"ghcr\.io/dbhq-uk/gannet:([0-9][0-9.]*[0-9])").Select(m => (File: f, Tag: m.Groups[1].Value)))
            .ToList();

        Assert.Contains(references, r => r.File == "deploy/docker/compose.yaml");
        Assert.All(references, r => Assert.True(r.Tag == newest.Groups[1].Value, $"{r.File} names {r.Tag}, but the newest release is {newest.Groups[1].Value}"));
    }
}
