using System.Collections;
using System.Reflection;
using System.Text.Json;
using Gannet.Core.Json;
using Gannet.Research.Prompts;
using Gannet.Research.Workflow.Executors;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Workflow;

public sealed record StructuredResult<T>(T Value, long InputTokens, long OutputTokens);

public sealed record PlanQueryResult(string Query, string Purpose);

public sealed record PlanResult(string Topic, List<string> Objectives, List<PlanQueryResult> Queries, List<string> Outline);

public sealed record FindingsResult(List<string> Findings);

public sealed record GapResult(List<string> Gaps, List<PlanQueryResult> FollowUpQueries);

/// <summary>
/// Asks a model for JSON of a known shape, with one repair attempt. Used by plan, extract and gap check.
/// Some providers ignore the schema (DeepSeek runs in JSON-object mode), so the answer is checked here: it must parse,
/// and no field the type says is never null may be missing or null.
/// </summary>
public static class StructuredCall
{
    private const int MaxParserErrorCharacters = 300;

    /// <summary>
    /// Logs only through <paramref name="chat"/>'s saved methods, and only the model's replies and the repair message.
    /// The caller logs the instructions and the first input itself, because it knows whether page text is in them.
    /// <paramref name="onUsage"/> is called with the tokens of each model call as soon as it completes (the answer, then
    /// the repair), so a later failure cannot lose what an earlier call spent. A caller that uses it must not add
    /// <see cref="ModelOutputException"/>'s totals again.
    /// </summary>
    public static async Task<StructuredResult<T>> GetAsync<T>(IChatClient client, Prompt prompt, string step, CancellationToken ct, ChatLog? chat = null, Func<long, long, ValueTask>? onUsage = null)
        where T : class
    {
        List<ChatMessage> messages = [new(ChatRole.System, prompt.System), new(ChatRole.User, prompt.User)];
        var options = new ChatOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema<T>(GannetJson.Options) };
        long input = 0, output = 0;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var response = await client.GetResponseAsync(messages, options, ct);
            input += response.Usage?.InputTokenCount ?? 0;
            output += response.Usage?.OutputTokenCount ?? 0;
            if (onUsage is not null)
            {
                await onUsage(response.Usage?.InputTokenCount ?? 0, response.Usage?.OutputTokenCount ?? 0);
            }

            if (chat is not null)
            {
                await chat.ReplyAsync(ExecutorText.SavedReply(response.Text));
            }

            // A cut-off answer would only be cut off again, and a filtered one has nothing to repair.
            if (response.FinishReason == ChatFinishReason.Length)
            {
                throw new ModelOutputException(step, $"The {step} step's model answer was cut off at its output limit.", input, output);
            }

            if (response.FinishReason == ChatFinishReason.ContentFilter)
            {
                throw new ModelOutputException(step, $"The {step} step's model answer was stopped by the provider, which reported a content filter or a reason gannet does not recognise.", input, output);
            }

            string error;
            try
            {
                var value = Parse<T>(response.Text);
                var shapeError = value is null ? "the JSON object was empty" : FindShapeError(value);
                if (value is not null && shapeError is null)
                {
                    return new StructuredResult<T>(value, input, output);
                }

                error = shapeError!;
            }
            catch (JsonException e)
            {
                // Safe to log in the chat: the parser's message may hold a character or a key from the model's own JSON,
                // never page text, because page text is never part of what the model is asked to return.
                error = CutParserError(e.Message);
            }

            if (attempt == 0)
            {
                var repair = $"That reply was not valid JSON for the requested shape ({error}). Reply with the JSON object only.";
                messages.AddRange(response.Messages);
                messages.Add(new ChatMessage(ChatRole.User, repair));
                if (chat is not null)
                {
                    await chat.InputAsync(repair);
                }
            }
        }

        throw new ModelOutputException(step, $"The {step} step's model answer could not be read in the expected shape after one repair attempt.", input, output);
    }

    /// <summary>The parser's own message describes the model's text, so it is kept short before it goes back to the model.</summary>
    internal static string CutParserError(string message) =>
        message.Length > MaxParserErrorCharacters ? message[..MaxParserErrorCharacters] : message;

    /// <summary>Accepts bare JSON, JSON in a code fence, or JSON with words around it.</summary>
    internal static T? Parse<T>(string text)
        where T : class
    {
        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            throw new JsonException("no JSON object found");
        }

        return JsonSerializer.Deserialize<T>(text[start..(end + 1)], GannetJson.Options);
    }

    /// <summary>
    /// The first field that is null where its type says it never is, looking inside objects and lists, as a path such
    /// as "queries[0].purpose"; null when the shape is whole. Names the field only, never the model's text.
    /// DTOs only: generics, dictionaries and [JsonIgnore] properties are not walked.
    /// </summary>
    internal static string? FindShapeError(object value) => Walk(value, string.Empty, new NullabilityInfoContext());

    private static string? Walk(object value, string path, NullabilityInfoContext context)
    {
        foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0 || property.PropertyType.IsValueType)
            {
                continue;
            }

            var name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            var error = Check(property.GetValue(value), path.Length == 0 ? name : $"{path}.{name}", context.Create(property), context);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    private static string? Check(object? item, string path, NullabilityInfo? info, NullabilityInfoContext context)
    {
        if (item is null)
        {
            return info?.ReadState == NullabilityState.Nullable ? null : $"the field {path} is missing or null";
        }

        if (item is string)
        {
            return null;
        }

        if (item is IEnumerable list and not IDictionary)
        {
            var elementInfo = info?.ElementType ?? info?.GenericTypeArguments.FirstOrDefault();
            var index = 0;
            foreach (var element in list)
            {
                var error = Check(element, $"{path}[{index}]", elementInfo, context);
                if (error is not null)
                {
                    return error;
                }

                index++;
            }

            return null;
        }

        // Only gannet's own result types: framework types have no shape to check.
        return item.GetType() is { IsValueType: false, Namespace: { } ns } && !ns.StartsWith("System", StringComparison.Ordinal)
            ? Walk(item, path, context)
            : null;
    }
}
