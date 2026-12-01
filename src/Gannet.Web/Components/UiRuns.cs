using Gannet.Core.Domain;

namespace Gannet.Web.Components;

/// <summary>How the UI words a run's state in lists.</summary>
public static class UiRuns
{
    public static string Status(RunStatus status) => status switch
    {
        RunStatus.Queued => "queued",
        RunStatus.Running => "running",
        RunStatus.Completed => "finished",
        RunStatus.Failed => "failed",
        RunStatus.Cancelled => "stopped",
        RunStatus.Interrupted => "interrupted",
        _ => "unknown",
    };

    /// <summary>The CSS modifier for a status: red for a run that did not finish.</summary>
    public static string StatusClass(RunStatus status) => status is RunStatus.Failed or RunStatus.Interrupted ? "bad" : status is RunStatus.Queued or RunStatus.Running ? "live" : string.Empty;

    /// <summary>"19th October 2026, 09:00".</summary>
    public static string When(DateTimeOffset date) => $"{UiDates.Long(date)}, {date:HH:mm}";
}
