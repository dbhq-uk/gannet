using System.Collections;
using System.Reflection;
using System.Text.Json;
using Gannet.Core.Domain;
using Gannet.Research.Workflow;

namespace Gannet.Research.Tests.Workflow;

/// <summary>
/// The persisted shape of <see cref="ResearchState"/>, pinned the way executor IDs are: a checkpoint stores the type
/// name, the property names and enums as numbers, so changing any of them breaks resume of an interrupted run.
/// If one of these tests fails, restore the shape. Add a member only by adding it to the golden list on purpose.
/// </summary>
public class ResearchStatePinTests
{
    [Fact]
    public void The_state_type_name_and_assembly_are_pinned()
    {
        Assert.Equal("Gannet.Research.Workflow.ResearchState", typeof(ResearchState).FullName);
        Assert.Equal("Gannet.Research", typeof(ResearchState).Assembly.GetName().Name);
    }

    [Fact]
    public void The_serialised_property_names_of_the_state_and_its_nested_types_are_pinned()
    {
        var names = new List<string>();
        Collect(typeof(ResearchState), [], names);

        Assert.Equal(
            [
                "Finding.source",
                "Finding.text",
                "PlannedQuery.purpose",
                "PlannedQuery.query",
                "Reference.formatted",
                "Reference.number",
                "Reference.source",
                "Reference.title",
                "Reference.url",
                "Report.citationCoverage",
                "Report.citationOffsets",
                "Report.markdown",
                "Report.references",
                "Report.sectionCount",
                "ReportSection.markdown",
                "ReportSection.title",
                "ResearchPlan.objectives",
                "ResearchPlan.outline",
                "ResearchPlan.queries",
                "ResearchPlan.topic",
                "ResearchState.findings",
                "ResearchState.mode",
                "ResearchState.pagesRead",
                "ResearchState.pendingQueries",
                "ResearchState.plan",
                "ResearchState.question",
                "ResearchState.report",
                "ResearchState.round",
                "ResearchState.runId",
                "ResearchState.searchAgain",
                "ResearchState.searchesRun",
                "ResearchState.sections",
                "ResearchState.sources",
                "ResearchState.usage",
                "Source.extracted",
                "Source.extractedFromPage",
                "Source.id",
                "Source.included",
                "Source.pageRead",
                "Source.query",
                "Source.reader",
                "Source.round",
                "Source.score",
                "Source.service",
                "Source.title",
                "Source.url",
                "SourceScore.level",
                "SourceScore.rules",
                "SourceScore.value",
                "UsageTotals.calls",
                "UsageTotals.inputTokens",
                "UsageTotals.outputTokens",
            ],
            names);
    }

    [Fact]
    public void Every_enum_the_state_holds_is_pinned_by_number()
    {
        // Checkpoints store enums as numbers by default, so reordering a member changes what a saved run means.
        var types = new HashSet<Type>();
        CollectTypes(typeof(ResearchState), types);
        var enums = types.Where(t => t.IsEnum).Select(t => t.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["CredibilityLevel", "ResearchMode"], enums);

        Assert.Equal([("Agent", 0), ("Fixed", 1)], Members<ResearchMode>());
        Assert.Equal([("Low", 0), ("Medium", 1), ("High", 2)], Members<CredibilityLevel>());
    }

    private static (string Name, int Value)[] Members<T>()
        where T : struct, Enum =>
        [.. Enum.GetValues<T>().Select(v => (v.ToString(), Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture))).OrderBy(m => m.Item2)];

    private static Type Element(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsArray)
        {
            return type.GetElementType()!;
        }

        return type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type) ? type.GetGenericArguments()[^1] : type;
    }

    private static void CollectTypes(Type type, HashSet<Type> seen)
    {
        type = Element(type);
        if (type.Namespace?.StartsWith("Gannet.", StringComparison.Ordinal) != true || !seen.Add(type))
        {
            return;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            CollectTypes(property.PropertyType, seen);
        }
    }

    private static void Collect(Type type, HashSet<Type> seen, List<string> names)
    {
        CollectTypes(type, seen);
        names.AddRange(seen.Where(t => !t.IsEnum && t != typeof(SourceId) && !t.IsPrimitive)
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() is null && p.Name != "EqualityContract")
                .Select(p => $"{t.Name}.{JsonNamingPolicy.CamelCase.ConvertName(p.Name)}")));
        names.Sort(StringComparer.Ordinal);
    }
}
