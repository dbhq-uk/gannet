namespace Gannet.Research.Workflow;

/// <summary>A run stopped on purpose, with a reason the person can act on (the source's guards).</summary>
public sealed class ResearchGuardException(string step, string reason) : Exception(reason)
{
    public string Step { get; } = step;
}

/// <summary>A model's answer could not be used even after one repair attempt.</summary>
public sealed class ModelOutputException(string step, string message) : Exception(message)
{
    public string Step { get; } = step;
}
