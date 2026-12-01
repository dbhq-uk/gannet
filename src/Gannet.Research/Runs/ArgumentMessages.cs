namespace Gannet.Research.Runs;

/// <summary>The words a person sees for bad input. One place, so the CLI, the API and MCP all say the same thing.</summary>
public static class ArgumentMessages
{
    /// <summary>The exception's message without the " (Parameter 'x')" that .NET adds to an <see cref="ArgumentException"/>.</summary>
    public static string Of(ArgumentException e) =>
        e is { ParamName: { Length: > 0 } name }
            ? e.Message.Replace($" (Parameter '{name}')", string.Empty, StringComparison.Ordinal)
            : e.Message;
}
