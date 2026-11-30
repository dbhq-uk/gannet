namespace Gannet.Research.Workflow;

/// <summary>Never change these: checkpoint resume matches executors by ID, so a rename breaks every interrupted run.</summary>
public static class ExecutorIds
{
    public const string Plan = "plan";
    public const string SearchAgent = "search-agent";
    public const string FixedSearch = "fixed-search";
    public const string Score = "score";
    public const string Extract = "extract";
    public const string GapCheck = "gap-check";
    public const string Write = "write";
    public const string Assemble = "assemble";
}
