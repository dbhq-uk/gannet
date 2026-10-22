using System.Text.RegularExpressions;
using Gannet.Research.Workflow;
using Gannet.TestSupport;

namespace Gannet.Research.Tests.Workflow;

/// <summary>
/// ChatEntry and ChatEntryLive have the same shape, so choosing the wrong one by hand would save page text.
/// Only <see cref="ChatLog"/> may build either. Two independent checks: the compiled IL (the scanner lives in
/// Gannet.TestSupport and the Web and Cli test projects run it over their own assemblies), and a text scan of every
/// source file under src/ that covers namespace-qualified and target-typed construction.
/// Not caught by either: Activator.CreateInstance and other reflection. Nothing in gannet builds events that way.
/// </summary>
public partial class ChatEntryConstructionTests
{
    private static readonly System.Reflection.Assembly[] Roots =
    [
        typeof(ChatLog).Assembly,
        typeof(Gannet.Providers.ProvidersServiceCollectionExtensions).Assembly,
    ];

    private static IReadOnlyList<System.Reflection.Assembly> Assemblies() => ChatEntryGuard.GannetAssemblies(Roots);

    [Fact]
    public void Only_ChatLog_builds_a_chat_entry_in_the_compiled_code()
    {
        var assemblies = Assemblies();

        Assert.True(ChatEntryGuard.MethodsScanned(assemblies) > 100, "The scan found almost no code; it is not looking at the right assemblies.");
        Assert.Empty(ChatEntryGuard.Offenders(assemblies));
    }

    [Fact]
    public void The_scan_does_find_a_construction_when_there_is_one()
    {
        // Guards the guard: ChatLog itself builds both types, so a scan that sees none is broken.
        Assert.True(ChatEntryGuard.ChatLogBuildsEntries(Assemblies()));
    }

    [Theory]
    [InlineData("var e = new ChatEntry(a, b);")]
    [InlineData("var e = new ChatEntryLive (a, b);")]
    [InlineData("var e = new Gannet.Core.Events.ChatEntry(a, b);")]
    [InlineData("var e = new global::Gannet.Core.Events.ChatEntryLive(a);")]
    [InlineData("ChatEntry e = new(a, b);")]
    [InlineData("ChatEntryLive e = new (a, b);")]
    [InlineData("ChatEntry? e = new(a, b);")]
    [InlineData("private ChatEntry entry = new(a);")]
    [InlineData("public ChatEntryLive Entry { get; } = new(a);")]
    [InlineData("public ChatEntry Entry { get; init; } = new(a);")]
    public void The_source_pattern_catches_each_way_of_writing_a_construction(string code)
    {
        Assert.Matches(Construction(), code);
    }

    [Theory]
    [InlineData("var e = new ChatLog(a, b);")]
    [InlineData("var e = new ChatEntries(a);")]
    [InlineData("public sealed record ChatEntry(string EntryId);")]
    [InlineData("ChatEntry e = other;")]
    [InlineData("var list = new List<ChatEntry>();")]
    public void The_source_pattern_leaves_other_code_alone(string code)
    {
        Assert.DoesNotMatch(Construction(), code);
    }

    [Fact]
    public void Only_ChatLog_builds_a_chat_entry_in_the_source()
    {
        var src = Path.Combine(RepositoryRoot(), "src");
        var allowed = new[] { Path.Combine("Gannet.Research", "Workflow", "ChatLog.cs"), Path.Combine("Gannet.Core", "Events", "RunEvents.cs") };
        var offenders = new List<string>();
        var files = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        foreach (var file in files)
        {
            if (allowed.Any(a => file.EndsWith(a, StringComparison.Ordinal)))
            {
                continue;
            }

            if (Construction().IsMatch(File.ReadAllText(file)))
            {
                offenders.Add(Path.GetRelativePath(src, file));
            }
        }

        Assert.True(files.Count > 50, "The scan found almost no source files.");
        Assert.Empty(offenders);
    }

    // new ChatEntry( or new ns.ChatEntry(, and a target-typed new( after a ChatEntry type, field, property or variable.
    [GeneratedRegex(@"new\s+(?:global::)?(?:[\w]+\.)*ChatEntry(?:Live)?\s*\(|\bChatEntry(?:Live)?\??\s+\w+\s*(?:\{[^}]*\}\s*)?=\s*new\s*\(")]
    private static partial Regex Construction();

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Gannet.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Gannet.slnx was not found above the test output folder.");
    }
}
