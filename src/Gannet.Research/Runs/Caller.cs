namespace Gannet.Research.Runs;

/// <summary>Who is asking. Front ends build this from the signed-in user; "local" in None mode.</summary>
public sealed record Caller(string Owner, bool IsAdmin)
{
    public static Caller Local { get; } = new("local", true);

    public bool CanSee(string owner) => IsAdmin || string.Equals(owner, Owner, StringComparison.Ordinal);
}
