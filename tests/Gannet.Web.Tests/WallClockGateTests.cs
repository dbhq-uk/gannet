using System.Text.RegularExpressions;

namespace Gannet.Web.Tests;

/// <summary>
/// The tests never wait on the wall clock. They use a fake clock or a signal. This gate reads every test source file and fails on the ways a test
/// could wait on real time, except the few listed in <see cref="Allowed"/>, each with its reason.
/// </summary>
public sealed partial class WallClockGateTests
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

    [GeneratedRegex(@"Task\.Delay\(")]
    private static partial Regex Delay();

    [GeneratedRegex(@"Task\.Delay\(\s*(System\.Threading\.)?Timeout\.Infinite(TimeSpan)?\b")]
    private static partial Regex InfiniteDelay();

    [GeneratedRegex(@"Thread\.Sleep\b")]
    private static partial Regex Sleep();

    [GeneratedRegex(@"\b(DateTime|DateTimeOffset)\.(UtcNow|Now)\b")]
    private static partial Regex RealNow();

    [GeneratedRegex(@"\bStopwatch\b")]
    private static partial Regex Watch();

    [GeneratedRegex(@"\bWaitForState\(.*(TimeSpan|Patient)")]
    private static partial Regex StateWithTimeout();

    [GeneratedRegex(@"new\s+(System\.Threading\.)?CancellationTokenSource\(\s*[^)\s]")]
    private static partial Regex TimedSource();

    [GeneratedRegex(@"\.CancelAfter\(")]
    private static partial Regex CancelAfter();

    /// <summary>The ways a line can wait on real time, by name.</summary>
    internal static IEnumerable<string> Offences(string line)
    {
        if (Delay().IsMatch(line) && !InfiniteDelay().IsMatch(line))
        {
            yield return "a finite Task.Delay";
        }

        if (Sleep().IsMatch(line))
        {
            yield return "Thread.Sleep";
        }

        if (RealNow().IsMatch(line))
        {
            yield return "the real clock";
        }

        if (Watch().IsMatch(line))
        {
            yield return "a Stopwatch";
        }

        if (StateWithTimeout().IsMatch(line))
        {
            yield return "WaitForState with a timeout";
        }

        if (TimedSource().IsMatch(line))
        {
            yield return "a CancellationTokenSource with a timer";
        }

        if (CancelAfter().IsMatch(line))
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

    private static IEnumerable<(string File, int Number, string Text)> Sources()
    {
        var root = TestsRoot();
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.Split('/').Any(part => part is "bin" or "obj") || relative.EndsWith("WallClockGateTests.cs", StringComparison.Ordinal))
            {
                continue;
            }

            var lines = File.ReadAllLines(path);
            for (var i = 0; i < lines.Length; i++)
            {
                yield return (relative, i + 1, lines[i]);
            }
        }
    }

    [Fact]
    public void No_test_waits_on_the_wall_clock_except_the_listed_ones()
    {
        var found = new List<string>();
        foreach (var (file, number, text) in Sources())
        {
            var code = text.TrimStart();
            if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith("///", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var offence in Offences(text))
            {
                if (!Allowed.Any(a => file.EndsWith(a.File, StringComparison.Ordinal) && text.Contains(a.Line, StringComparison.Ordinal)))
                {
                    found.Add($"{file}:{number}: {offence}: {code}");
                }
            }
        }

        Assert.True(found.Count == 0, "Tests must use a fake clock or a signal, not real time:\n" + string.Join('\n', found));
    }

    [Fact]
    public void Every_allowed_entry_has_a_reason_and_still_matches_a_line()
    {
        var sources = Sources().ToList();
        foreach (var entry in Allowed)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Reason), $"{entry.File} {entry.Line} has no reason");
            Assert.Contains(sources, s => s.File.EndsWith(entry.File, StringComparison.Ordinal) && s.Text.Contains(entry.Line, StringComparison.Ordinal) && Offences(s.Text).Any());
        }
    }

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
    [InlineData("page.WaitForState(() => ok);", false)]
    [InlineData("using var c = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));", true)]
    [InlineData("using var c = new CancellationTokenSource(Limit);", true)]
    [InlineData("using var c = new CancellationTokenSource();", false)]
    [InlineData("c.CancelAfter(100);", true)]
    [InlineData("await Task.Yield();", false)]
    public void The_scanner_flags_the_ways_to_wait_on_real_time(string line, bool flagged) => Assert.Equal(flagged, Offences(line).Any());
}
