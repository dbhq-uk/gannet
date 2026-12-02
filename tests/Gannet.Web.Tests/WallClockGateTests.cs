using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Gannet.Web.Tests;

/// <summary>
/// The tests never wait on the wall clock. They use a fake clock or a signal. This gate reads every test source file and fails on the ways a test
/// could wait on real time, except the few listed in <see cref="Allowed"/>, each with its reason.
/// </summary>
public sealed class WallClockGateTests
{
    // One entry per kind of line that is kept. A hit is allowed only when its file ends with File and its line contains Line. Every entry needs a reason,
    // and an entry that no line matches fails, so the list cannot go stale.
    private sealed record Entry(string File, string Line, string Reason);

    private static readonly Entry[] Allowed =
    [
        new("Gannet.Research.Tests/Runs/RunServiceTests.cs", "CancellationTokenSource(Limit)", "hang guard of 120 s; it never decides a result"),
        new("Gannet.Web.Tests/Mcp/McpHttpTests.cs", "CancellationTokenSource(Limit)", "hang guard of 120 s; it never decides a result"),
        new("Gannet.Web.Tests/Ui/RunPagePrerenderTests.cs", "CancellationTokenSource(TimeSpan.FromSeconds(120))", "hang guard of 120 s; it never decides a result"),
        new("Gannet.Web.Tests/Api/RunsApiTests.cs", "CancellationTokenSource(TimeSpan.FromSeconds(120))", "hang guard of 120 s; it never decides a result"),
        new("Gannet.Web.Tests/Ui/ExportEndpointTests.cs", "CancellationTokenSource(TimeSpan.FromSeconds(120))", "hang guard of 120 s; it never decides a result"),
        new("Gannet.Cli.Tests/ServerModeTests.cs", "CancellationTokenSource(TimeSpan.FromSeconds(120))", "hang guard of 120 s; it never decides a result"),
        new("Gannet.Providers.Tests/Models/ModelRetryTests.cs", "CancellationTokenSource(TimeSpan.FromMinutes(2))", "hang guard of 2 minutes; it never decides a result"),
        new("Gannet.TestSupport/Waiting.cs", "CancellationTokenSource(TimeSpan.FromSeconds(60))", "hang guard of 60 s on a yield loop; it never decides a result"),
        new("Gannet.Providers.Tests/Search/BraveSearchTests.cs", "Stopwatch", "deliberate performance guard with a 60 to 120 s bound, ruled in the Phase 3 review"),
        new("Gannet.Providers.Tests/Readers/HtmlDepthTests.cs", "Stopwatch", "deliberate performance guard with a 60 to 120 s bound, ruled in the Phase 3 review"),
        new("Gannet.Providers.Tests/Models/OpenRouterDeepSeekTests.cs", "Stopwatch", "deliberate performance guard with a 60 to 120 s bound, ruled in the Phase 3 review"),
        new("Gannet.Core.Tests/Citations/CitationCheckerTests.cs", "Stopwatch", "deliberate performance guard with a 60 to 120 s bound, ruled in the Phase 3 review"),
        new("Gannet.Providers.Tests/Http/HttpErrorsTests.cs", "DateTimeOffset.UtcNow", "a Retry-After date relative to now with a wide range and no wait"),
    ];

    /// <summary>One way of waiting on real time, found in a syntax tree: where, what, and the whole expression with its whitespace removed.</summary>
    internal sealed record Hit(int Line, string Offence, string Text);

    private static string Squash(SyntaxNode node) => string.Concat(node.ToString().Where(c => !char.IsWhiteSpace(c)));

    private static readonly HashSet<string> InfiniteArguments =
    [
        "Timeout.Infinite", "Timeout.InfiniteTimeSpan",
        "System.Threading.Timeout.Infinite", "System.Threading.Timeout.InfiniteTimeSpan",
    ];

    private static readonly HashSet<string> RealClocks = ["DateTime", "DateTimeOffset"];

    /// <summary>
    /// The ways a source file waits on real time, found from its syntax tree, so an expression split over several lines is read whole.
    /// Comments are not code and are never scanned.
    /// </summary>
    internal static IEnumerable<Hit> Scan(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            switch (node)
            {
                case InvocationExpressionSyntax call:
                    foreach (var offence in InvocationOffences(call))
                    {
                        yield return new Hit(line, offence, Squash(call));
                    }

                    break;
                case ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: > 0 } create
                    when Squash(create.Type) is "CancellationTokenSource" or "System.Threading.CancellationTokenSource":
                    yield return new Hit(line, "a CancellationTokenSource with a timer", Squash(create));
                    break;
                case MemberAccessExpressionSyntax { Name.Identifier.Text: "UtcNow" or "Now" } access when RealClocks.Contains(Squash(access.Expression)):
                    yield return new Hit(line, "the real clock", Squash(access));
                    break;
                case IdentifierNameSyntax { Identifier.Text: "Stopwatch" } name:
                    yield return new Hit(line, "a Stopwatch", Squash(name));
                    break;
            }
        }
    }

    private static IEnumerable<string> InvocationOffences(InvocationExpressionSyntax call)
    {
        var (receiver, method) = call.Expression switch
        {
            MemberAccessExpressionSyntax m => (Squash(m.Expression), m.Name.Identifier.Text),
            IdentifierNameSyntax i => ("", i.Identifier.Text),
            _ => ("", ""),
        };
        var arguments = call.ArgumentList.Arguments;

        if (method == "Delay" && receiver is "Task" or "System.Threading.Tasks.Task"
            && !(arguments.Count > 0 && InfiniteArguments.Contains(Squash(arguments[0].Expression))))
        {
            yield return "a finite Task.Delay";
        }

        if (method == "Sleep" && receiver is "Thread" or "System.Threading.Thread")
        {
            yield return "Thread.Sleep";
        }

        // bUnit's WaitForState polls in real time and, with no timeout, gives up after one real second.
        if (method == "WaitForState")
        {
            yield return arguments.Count > 1 ? "WaitForState with a timeout" : "WaitForState without a timeout (bUnit's default is one real second)";
        }

        if (method == "CancelAfter")
        {
            yield return "CancelAfter";
        }
    }

    private static string TestsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Gannet.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir!.FullName, "tests");
    }

    private static IEnumerable<(string File, Hit Hit)> Hits()
    {
        var root = TestsRoot();
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.Split('/').Any(part => part is "bin" or "obj") || relative.EndsWith("WallClockGateTests.cs", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var hit in Scan(File.ReadAllText(path)))
            {
                yield return (relative, hit);
            }
        }
    }

    private static bool IsAllowed(string file, Hit hit, Entry entry) =>
        file.EndsWith(entry.File, StringComparison.Ordinal) && hit.Text.Contains(string.Concat(entry.Line.Where(c => !char.IsWhiteSpace(c))), StringComparison.Ordinal);

    [Fact]
    public void No_test_waits_on_the_wall_clock_except_the_listed_ones()
    {
        var found = Hits()
            .Where(h => !Allowed.Any(a => IsAllowed(h.File, h.Hit, a)))
            .Select(h => $"{h.File}:{h.Hit.Line}: {h.Hit.Offence}: {h.Hit.Text}")
            .ToList();

        Assert.True(found.Count == 0, "Tests must use a fake clock or a signal, not real time:\n" + string.Join('\n', found));
    }

    [Fact]
    public void Every_allowed_entry_has_a_reason_and_still_matches_a_line()
    {
        var hits = Hits().ToList();
        foreach (var entry in Allowed)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Reason), $"{entry.File} {entry.Line} has no reason");
            Assert.Contains(hits, h => IsAllowed(h.File, h.Hit, entry));
        }
    }

    private static bool Flagged(string snippet) => Scan("class C { async System.Threading.Tasks.Task M() {\n" + snippet + "\n;}}").Any();

    [Theory]
    [InlineData("await Task.Delay(20);", true)]
    [InlineData("await Task.Delay(Random.Shared.Next(0, 3), ct);", true)]
    [InlineData("await Task.Delay(TimeSpan.FromSeconds(1));", true)]
    [InlineData("await Task.Delay(Timeout.Infinite, ct);", false)]
    [InlineData("await Task.Delay(Timeout.InfiniteTimeSpan, ct);", false)]
    [InlineData("Thread.Sleep(10);", true)]
    [InlineData("while (x && DateTime.UtcNow < deadline)", true)]
    [InlineData("var t = DateTimeOffset.Now;", true)]
    [InlineData("var t = Stopwatch.StartNew();", true)]
    [InlineData("page.WaitForState(() => ok, TimeSpan.FromMilliseconds(500));", true)]
    [InlineData("page.WaitForState(() => ok);", true)]
    [InlineData("page.WaitForState(() => ok, Patient);", true)]
    [InlineData("WaitForState(() => ok);", true)]
    [InlineData("page.WaitForAssertion(() => Assert.True(ok));", false)]
    [InlineData("using var c = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));", true)]
    [InlineData("using var c = new CancellationTokenSource(Limit);", true)]
    [InlineData("using var c = new CancellationTokenSource();", false)]
    [InlineData("c.CancelAfter(100);", true)]
    [InlineData("await Task.Yield();", false)]
    [InlineData("await Task.Delay(\n    TimeSpan.FromSeconds(1),\n    ct);", true)]
    [InlineData("await Task\n    .Delay(\n        20);", true)]
    [InlineData("await Task.Delay(\n    Timeout.Infinite,\n    ct);", false)]
    [InlineData("await Task.Delay(\n    Timeout\n        .InfiniteTimeSpan);", false)]
    [InlineData("using var c = new CancellationTokenSource(\n    TimeSpan.FromMilliseconds(50));", true)]
    [InlineData("using var c = new\n    CancellationTokenSource(\n        Limit);", true)]
    [InlineData("using var c = new CancellationTokenSource(\n);", false)]
    [InlineData("page.WaitForState(\n    () => ok,\n    TimeSpan.FromMilliseconds(500));", true)]
    [InlineData("page.WaitForState(\n    () => ok);", true)]
    [InlineData("c\n    .CancelAfter(\n        100);", true)]
    [InlineData("// await Task.Delay(20);", false)]
    [InlineData("var t = DateTimeOffset\n    .UtcNow;", true)]
    public void The_scanner_flags_the_ways_to_wait_on_real_time(string line, bool flagged) => Assert.Equal(flagged, Flagged(line));
}
