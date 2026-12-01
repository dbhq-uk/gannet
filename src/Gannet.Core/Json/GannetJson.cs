using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Gannet.Core.Json;

/// <summary>The one set of JSON settings for run records, events, checkpoints, the API and MCP.</summary>
public static class GannetJson
{
    public static JsonSerializerOptions Options { get; } = Freeze(CreateOptions());

    /// <summary>A fresh, mutable copy, for callers that must add converters.</summary>
    public static JsonSerializerOptions CreateOptions()
    {
        // A resolver is set up front: the MCP SDK reads these options as they are and refuses ones that have none.
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower));
        return options;
    }

    private static JsonSerializerOptions Freeze(JsonSerializerOptions options)
    {
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
