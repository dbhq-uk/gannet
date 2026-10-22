using System.Collections;
using System.Reflection;
using System.Text.Json;
using Gannet.Core.Domain;
using Gannet.Core.Json;
using Gannet.Research.Workflow;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;

namespace Gannet.Research.Tests.Workflow;

public class ResearchStateJsonTests
{
    // Names that would mean page text or a search snippet reached a checkpoint. "markdown" is not here on purpose:
    // the model's own report sections carry it. "text" is allowed only on a finding (the model's own words).
    private static readonly string[] DeniedNames = ["text", "snippet", "content", "pageText", "body", "excerpt", "html", "markdownPage"];

    private static ResearchState Populated() => new()
    {
        RunId = "r_abcdefghijkm",
        Question = "Q",
        Mode = ResearchMode.Fixed,
        Plan = new ResearchPlan("T", ["O"], [new PlannedQuery("q", "p")], ["A"]),
        Sources = [new Source(new SourceId(1), new Uri("https://a.example/"), "A", "fake", "q", 0) { PageRead = true, Reader = "builtin", Score = new SourceScore(70, CredibilityLevel.High, ["HTTPS"]), Included = true, Extracted = true }],
        Findings = [new Finding(new SourceId(1), "A finding.")],
        SearchesRun = ["q"],
        PendingQueries = [new PlannedQuery("q2", "p2")],
        Sections = [new ReportSection("A", "Text [S1].")],
        Report = new Report("# T", [new Reference(1, new SourceId(1), new Uri("https://a.example/"), "A", "A. https://a.example/")], 1.0, 1),
        Usage = new UsageTotals(1, 2, 3),
        Round = 1,
        PagesRead = 1,
    };

    [Fact]
    public void State_round_trips_and_carries_no_page_text()
    {
        var state = new ResearchState
        {
            RunId = "r_abcdefghijkm",
            Question = "Q",
            Mode = ResearchMode.Fixed,
            Plan = new ResearchPlan("T", ["O"], [new PlannedQuery("q", "p")], ["A"]),
            Sources = [new Source(new SourceId(1), new Uri("https://a.example/"), "A", "fake", "q", 0) { PageRead = true, Reader = "builtin" }],
            Findings = [new Finding(new SourceId(1), "A finding.")],
            Round = 1,
        };

        var json = JsonSerializer.Serialize(state, GannetJson.Options);
        var back = JsonSerializer.Deserialize<ResearchState>(json, GannetJson.Options)!;

        Assert.Equal(state.Sources[0], back.Sources[0]);
        Assert.Equal("A finding.", back.Findings[0].Text);
        Assert.DoesNotContain("snippet", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("markdown\"", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_fully_populated_state_round_trips()
    {
        var state = Populated();
        var back = JsonSerializer.Deserialize<ResearchState>(JsonSerializer.Serialize(state, GannetJson.Options), GannetJson.Options)!;

        // Records compare lists by reference, so the score is compared by its parts.
        Assert.Equal(state.Sources[0] with { Score = null }, back.Sources[0] with { Score = null });
        Assert.Equal(state.Sources[0].Score!.Value, back.Sources[0].Score!.Value);
        Assert.Equal(state.Sources[0].Score!.Rules, back.Sources[0].Score!.Rules);
        Assert.Equal(state.Plan!.Queries, back.Plan!.Queries);
        Assert.Equal(state.PendingQueries, back.PendingQueries);
        Assert.Equal(state.Sections, back.Sections);
        Assert.Equal(state.Usage, back.Usage);
        Assert.Equal(state.Round, back.Round);
        Assert.Equal(state.PagesRead, back.PagesRead);
        Assert.Equal(state.Report!.Markdown, back.Report!.Markdown);
    }

    [Fact]
    public void No_serialised_property_is_named_for_page_text_or_snippets_except_a_findings_text()
    {
        var json = JsonSerializer.Serialize(Populated(), GannetJson.Options);
        Assert.True(AssertNoDeniedNames(JsonDocument.Parse(json).RootElement));
    }

    private sealed class CapturingStore : ICheckpointStore<JsonElement>
    {
        private readonly List<(CheckpointInfo Info, JsonElement Value)> saved = [];

        public IReadOnlyList<JsonElement> Values => [.. saved.Select(s => s.Value)];

        public ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent = null) =>
            new(saved.Where(s => s.Info.SessionId == sessionId).Select(s => s.Info).ToList());

        public ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent = null)
        {
            var info = new CheckpointInfo(sessionId, Guid.NewGuid().ToString("N"));
            saved.Add((info, value.Clone()));
            return new(info);
        }

        public ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key) =>
            new(saved.Single(s => s.Info == key).Value);
    }

    private sealed class Producer() : Executor<string, ResearchState>("producer")
    {
        public override ValueTask<ResearchState> HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default) => new(Populated());
    }

    [YieldsOutput(typeof(string))]
    private sealed class Sink() : Executor<ResearchState>("sink")
    {
        public override async ValueTask HandleAsync(ResearchState message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
            await context.YieldOutputAsync(message.RunId, cancellationToken);
    }

    [Fact]
    public async Task A_checkpoint_holding_the_state_carries_no_page_text_or_snippet_names()
    {
        var store = new CapturingStore();
        var manager = CheckpointManager.CreateJson(store, GannetJson.CreateOptions());
        var producer = new Producer();
        var sink = new Sink();
        var workflow = new WorkflowBuilder(producer).AddEdge(producer, sink).WithOutputFrom(sink).Build();

        await using (var run = await InProcessExecution.RunStreamingAsync(workflow, "go", manager, "s1"))
        {
            await foreach (var evt in run.WatchStreamAsync())
            {
                if (evt is WorkflowErrorEvent error)
                {
                    Assert.Fail($"Workflow failed: {error.Exception}");
                }

                if (evt is WorkflowOutputEvent)
                {
                    break;
                }
            }
        }

        Assert.NotEmpty(store.Values);
        // The state really is in the checkpoint: without this the walk below could pass on an empty document.
        Assert.Contains(store.Values, v => v.GetRawText().Contains("A finding.", StringComparison.Ordinal));
        var withState = 0;
        foreach (var checkpoint in store.Values)
        {
            withState += AssertNoDeniedNames(checkpoint) ? 1 : 0;
        }

        Assert.True(withState > 0, "No checkpoint held the state's findings.");
    }

    // Returns whether the document held the state's findings, so a test can prove the walk was not over an empty document.
    private static bool AssertNoDeniedNames(JsonElement root)
    {
        var names = new List<string>();
        CollectNames(root, "", names);
        foreach (var path in names)
        {
            var name = path[(path.LastIndexOf('.') + 1)..];
            if (path.EndsWith("findings[].text", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.DoesNotContain(DeniedNames, d => string.Equals(d, name, StringComparison.OrdinalIgnoreCase));
        }

        return names.Any(n => n.EndsWith("findings[].text", StringComparison.Ordinal));
    }

    [Fact]
    public void No_property_in_the_state_type_graph_is_named_for_page_text_or_snippets_except_a_findings_text()
    {
        var offenders = new List<string>();
        Walk(typeof(ResearchState), "ResearchState", [], offenders);
        Assert.Empty(offenders);
    }

    [Fact]
    public void Pages_and_snippets_are_not_part_of_the_state_and_are_not_public_on_the_run_context()
    {
        // The stores are private to RunContext, behind StorePage and StoreSnippet (which cap what is kept).
        Assert.DoesNotContain(typeof(RunContext).GetMembers(BindingFlags.Public | BindingFlags.Instance), m => m.Name is "Pages" or "Snippets");
        Assert.NotNull(typeof(RunContext).GetMethod("StorePage"));
        Assert.NotNull(typeof(RunContext).GetMethod("StoreSnippet"));

        var graph = new HashSet<Type>();
        CollectTypes(typeof(ResearchState), graph);
        foreach (var type in graph)
        {
            Assert.Null(type.GetProperty("Pages"));
            Assert.Null(type.GetProperty("Snippets"));
            Assert.DoesNotContain(type.GetProperties(), p => p.PropertyType.IsGenericType
                && p.PropertyType.GetGenericArguments().SequenceEqual([typeof(SourceId), typeof(string)]));
        }
    }

    private static void CollectNames(JsonElement element, string path, List<string> names)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var next = path.Length == 0 ? property.Name : path + "." + property.Name;
                    names.Add(next);
                    CollectNames(property.Value, next, names);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectNames(item, path + "[]", names);
                }

                break;
        }
    }

    private static Type Element(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType()!;
        }

        return type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type) ? type.GetGenericArguments()[^1] : type;
    }

    private static void CollectTypes(Type type, HashSet<Type> seen)
    {
        type = Nullable.GetUnderlyingType(type) ?? Element(type);
        if (type.Assembly != typeof(ResearchState).Assembly && type.Namespace?.StartsWith("Gannet.", StringComparison.Ordinal) != true)
        {
            return;
        }

        if (!seen.Add(type))
        {
            return;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            CollectTypes(property.PropertyType, seen);
        }
    }

    private static void Walk(Type type, string path, HashSet<Type> seen, List<string> offenders)
    {
        type = Nullable.GetUnderlyingType(type) ?? Element(type);
        if (type.Namespace?.StartsWith("Gannet.", StringComparison.Ordinal) != true || !seen.Add(type))
        {
            return;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var allowed = type == typeof(Finding) && property.Name == "Text";
            if (!allowed && DeniedNames.Any(d => string.Equals(d, property.Name, StringComparison.OrdinalIgnoreCase)))
            {
                offenders.Add($"{path}.{property.Name}");
            }

            Walk(property.PropertyType, path + "." + property.Name, seen, offenders);
        }

        seen.Remove(type);
    }
}
