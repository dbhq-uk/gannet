using System.Reflection;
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
}
