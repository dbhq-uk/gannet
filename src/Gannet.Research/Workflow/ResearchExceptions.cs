namespace Gannet.Research.Workflow;

/// <summary>A run stopped on purpose, with a reason the person can act on (the source's guards).</summary>
public sealed class ResearchGuardException(string step, string reason) : Exception(reason)
{
    public string Step { get; } = step;
}

/// <summary>
/// A model's answer could not be used even after one repair attempt. The tokens already spent on the step's calls are
/// carried so the caller can still add them to the run's total.
/// </summary>
public sealed class ModelOutputException(string step, string message, long inputTokens = 0, long outputTokens = 0) : Exception(message)
{
    public string Step { get; } = step;

    public long InputTokens { get; } = inputTokens;

    public long OutputTokens { get; } = outputTokens;
}
