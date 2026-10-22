using System.Collections;
using System.Reflection;
using System.Text.Json;
using Gannet.Core.Domain;
using Gannet.Core.Json;
using Gannet.Research.Workflow;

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
        var names = new List<string>();
        CollectNames(JsonDocument.Parse(json).RootElement, "", names);

        Assert.Contains("findings[].text", names);
        foreach (var path in names)
        {
            var name = path[(path.LastIndexOf('.') + 1)..];
            if (path == "findings[].text")
            {
                continue;
            }

            Assert.DoesNotContain(DeniedNames, d => string.Equals(d, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void No_property_in_the_state_type_graph_is_named_for_page_text_or_snippets_except_a_findings_text()
    {
        var offenders = new List<string>();
        Walk(typeof(ResearchState), "ResearchState", [], offenders);
        Assert.Empty(offenders);
    }

    [Fact]
    public void Pages_and_snippets_live_only_on_the_run_context()
    {
        Assert.NotNull(typeof(RunContext).GetProperty("Pages"));
        Assert.NotNull(typeof(RunContext).GetProperty("Snippets"));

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
