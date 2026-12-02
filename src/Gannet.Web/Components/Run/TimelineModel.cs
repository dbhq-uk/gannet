using System.Globalization;
using System.Text;
using Gannet.Core.Domain;
using Gannet.Core.Events;

namespace Gannet.Web.Components.Run;

/// <summary>Folds a run's events into what the Run page shows. Pure: no services, easy to test and to replay.</summary>
public sealed class TimelineModel
{
    public sealed class QueryView(string query, string? reason)
    {
        public string Query { get; } = query;
        public string? Reason { get; } = reason;
        public List<SourceId> SourceIds { get; } = [];
        public string? Failure { get; set; }
    }

    public sealed class RoundView(int round)
    {
        public int Round { get; } = round;
        public List<QueryView> Queries { get; } = [];
    }

    public sealed class SourceView(SourceId id, string title, Uri url)
    {
        public SourceId Id { get; } = id;
        public string Title { get; } = title;
        public Uri Url { get; } = url;
        public string State { get; set; } = "found";
        public string? Reader { get; set; }
        public int? Characters { get; set; }
        public int? Score { get; set; }
        public CredibilityLevel? Level { get; set; }
        public bool? Included { get; set; }
        public IReadOnlyList<string> Rules { get; set; } = [];
        public List<string> Findings { get; } = [];
        public List<string> ReaderFailures { get; } = [];

        /// <summary>The site said the page does not exist (a reader failed with kind "gone"). No other reader was tried.</summary>
        public bool Gone { get; set; }
    }

    public sealed class SectionView(int index, string title)
    {
        private readonly StringBuilder text = new();

        public int Index { get; } = index;
        public string Title { get; } = title;
        public string Text => text.ToString();
        public bool Done { get; set; }
        public int Characters { get; set; }

        /// <summary>The writer gave up on this section (it sent "written" with no characters and no saved reply).</summary>
        public bool Dropped { get; set; }

        public void Append(string part) => text.Append(part);

        public void Clear() => text.Clear();
    }

    public sealed record EntryView(string Id, ChatEntryKind Kind, string Text, bool Live);

    public sealed class ChatView(ChatLane lane, string chat, string title)
    {
        public ChatLane Lane { get; } = lane;
        public string Chat { get; } = chat;
        public string Title { get; } = title;
        public List<EntryView> Entries { get; } = [];
    }

    private DateTimeOffset? firstAt;
    private DateTimeOffset? lastAt;

    public RunStarted? Started { get; private set; }
    public ResearchPlan? Plan { get; private set; }
    public List<RoundView> Rounds { get; } = [];
    public Dictionary<SourceId, SourceView> Sources { get; } = [];
    public List<GapChecked> Gaps { get; } = [];
    public SortedDictionary<int, SectionView> Sections { get; } = [];
    public List<string> Notices { get; } = [];
    public List<CitationRemoved> RemovedCitations { get; } = [];
    public ReportReady? Ready { get; private set; }
    public RunFinished? Finished { get; private set; }

    /// <summary>
    /// The latest live text of each lane, for the screen reader's live regions. Plan, Search and Read hold the text of the last
    /// <see cref="ChatEntryLive"/>, which the saved copy of the same entry never replaces; Write holds the section being written.
    /// </summary>
    public Dictionary<ChatLane, string> LiveText { get; } = new()
    {
        [ChatLane.Plan] = string.Empty,
        [ChatLane.Search] = string.Empty,
        [ChatLane.Read] = string.Empty,
        [ChatLane.Write] = string.Empty,
    };

    /// <summary>The section whose draft the Write live region holds, while up to three sections stream at once.</summary>
    private int? writeAnnouncer;

    /// <summary>The chats in each column, in the order they started.</summary>
    public Dictionary<ChatLane, List<ChatView>> Chats { get; } = new()
    {
        [ChatLane.Plan] = [],
        [ChatLane.Search] = [],
        [ChatLane.Read] = [],
        [ChatLane.Write] = [],
    };

    public int SearchCount => Rounds.Sum(r => r.Queries.Count);

    public int PagesRead => Sources.Values.Count(s => s.State == "read");

    public int SectionTotal { get; private set; }

    public int SectionsDone => Sections.Values.Count(s => s.Done);

    /// <summary>Model calls and tokens, summed from the usage events.</summary>
    public UsageTotals Usage { get; private set; } = UsageTotals.Zero;

    /// <summary>From the first event to the latest, by the events' own times. Nothing reads a clock.</summary>
    public TimeSpan? Elapsed => firstAt is { } first && lastAt is { } last && last >= first ? last - first : null;

    /// <summary>How many events have been folded in.</summary>
    public int Applied { get; private set; }

    public void Apply(RunEvent e)
    {
        Applied++;
        if (e.At != default)
        {
            firstAt ??= e.At;
            lastAt = lastAt is { } seen && seen > e.At ? seen : e.At;
        }

        switch (e)
        {
            case RunStarted s:
                Started = s;
                break;
            case PlanReady p:
                Plan = p.Plan;
                break;
            case SearchStarted s:
                Round(s.Round).Queries.Add(new QueryView(s.Query, s.Reason));
                break;
            case SearchResults r:
                var query = Round(r.Round).Queries.LastOrDefault(q => q.Query == r.Query);
                foreach (var source in r.Sources)
                {
                    Sources.TryAdd(source.Id, new SourceView(source.Id, source.Title, source.Url));
                    query?.SourceIds.Add(source.Id);
                }

                break;
            case SearchFailed f:
                if (Round(f.Round).Queries.LastOrDefault(q => q.Query == f.Query) is { } failed)
                {
                    failed.Failure = $"{f.Service}: {f.Error}";
                }

                Notices.Add($"Search \"{f.Query}\" failed ({f.Error}): {f.Message}");
                break;
            case PageReadStarted s when Sources.TryGetValue(s.Source, out var reading):
                reading.State = "reading";
                break;
            case PageReadFailed f when Sources.TryGetValue(f.Source, out var failing):
                failing.ReaderFailures.Add($"{f.Reader}: {f.Error}");
                if (failing.State != "read")
                {
                    failing.State = "failed";
                    failing.Gone = f.Error == "gone";
                }

                break;
            case PageRead r when Sources.TryGetValue(r.Source, out var read):
                (read.State, read.Reader, read.Characters) = ("read", r.Reader, r.Characters);
                break;
            case SourceScored s when Sources.TryGetValue(s.Source, out var scored):
                (scored.Score, scored.Level, scored.Included, scored.Rules) = (s.Score, s.Level, s.Included, s.Rules);
                break;
            case FindingsExtracted f when Sources.TryGetValue(f.Source, out var extracted):
                // Replaced, not added: a resumed run sends a source's findings again.
                extracted.Findings.Clear();
                extracted.Findings.AddRange(f.Findings);
                break;
            case GapChecked g:
                Gaps.Add(g);
                break;
            case SectionStarted s:
                Sections[s.Index] = new SectionView(s.Index, s.Title);
                SectionTotal = Math.Max(SectionTotal, s.Total);
                ChatFor(ChatLane.Write, $"write-{s.Index}", s.Title);
                if (writeAnnouncer == s.Index)
                {
                    // A resumed run starts this section again: its old draft is gone.
                    HandOverWriteAnnouncer();
                }

                break;
            case SectionDelta d when Sections.TryGetValue(d.Index, out var drafting):
                drafting.Append(d.Text);
                Stream(d.Index, drafting);
                if (writeAnnouncer is null || !Sections.TryGetValue(writeAnnouncer.Value, out var owner) || owner.Done)
                {
                    writeAnnouncer = d.Index;
                }

                if (writeAnnouncer == d.Index)
                {
                    LiveText[ChatLane.Write] = drafting.Text;
                }

                break;
            case SectionWritten w when Sections.TryGetValue(w.Index, out var written):
                written.Done = true;
                written.Characters = w.Characters;
                if (w.Characters == 0)
                {
                    // The writer dropped the section and sent no saved reply, so the draft must not stay on screen as if it were finished.
                    written.Dropped = true;
                    written.Clear();
                    Chats[ChatLane.Write].FirstOrDefault(c => c.Chat == $"write-{w.Index}")?.Entries.RemoveAll(x => x.Id == $"write-{w.Index}#stream");
                }

                if (writeAnnouncer == w.Index)
                {
                    HandOverWriteAnnouncer();
                }

                break;
            case CitationRemoved c:
                RemovedCitations.Add(c);
                Notices.Add(string.Create(CultureInfo.InvariantCulture, $"Removed {c.Citation} in \"{c.Section}\": {c.Reason}"));
                break;
            case ModelUsage u:
                Usage = new UsageTotals(Usage.Calls + u.Calls, Usage.InputTokens + u.InputTokens, Usage.OutputTokens + u.OutputTokens);
                break;
            case ReportReady r:
                Ready = r;
                break;
            case RunFinished f:
                Finished = f;
                break;
            case ChatEntryLive live:
                {
                    var view = ChatFor(live.Lane, live.Chat, live.ChatTitle);
                    LiveText[live.Lane] = live.Text;
                    var at = view.Entries.FindIndex(x => x.Id == live.EntryId);
                    var entry = new EntryView(live.EntryId, live.Kind, live.Text, Live: true);
                    if (at >= 0)
                    {
                        view.Entries[at] = entry;
                    }
                    else
                    {
                        view.Entries.Add(entry);
                    }

                    break;
                }

            case ChatEntry saved:
                {
                    var view = ChatFor(saved.Lane, saved.Chat, saved.ChatTitle);
                    if (view.Entries.All(x => x.Id != saved.EntryId))
                    {
                        view.Entries.Add(new EntryView(saved.EntryId, saved.Kind, saved.Text, Live: false));
                    }

                    if (saved.Lane == ChatLane.Write && saved.Kind == ChatEntryKind.Reply)
                    {
                        view.Entries.RemoveAll(x => x.Id == $"{saved.Chat}#stream");
                    }

                    break;
                }
        }
    }

    /// <summary>
    /// The announced section has finished, was dropped or started again. The region moves to the lowest-index section still
    /// streaming, or empties when none is.
    /// </summary>
    private void HandOverWriteAnnouncer()
    {
        var next = Sections.Values.FirstOrDefault(x => !x.Done && x.Text.Length > 0 && x.Index != writeAnnouncer);
        writeAnnouncer = next?.Index;
        LiveText[ChatLane.Write] = next?.Text ?? string.Empty;
    }

    /// <summary>The streaming draft of a section is one live Reply entry in that section's Write chat, until the checked reply replaces it.</summary>
    private void Stream(int index, SectionView section)
    {
        var chat = ChatFor(ChatLane.Write, $"write-{index}", section.Title);
        var id = $"write-{index}#stream";
        var entry = new EntryView(id, ChatEntryKind.Reply, section.Text, Live: true);
        var at = chat.Entries.FindIndex(x => x.Id == id);
        if (at >= 0)
        {
            chat.Entries[at] = entry;
        }
        else
        {
            chat.Entries.Add(entry);
        }
    }

    private ChatView ChatFor(ChatLane lane, string chat, string title)
    {
        var view = Chats[lane].FirstOrDefault(c => c.Chat == chat);
        if (view is null)
        {
            view = new ChatView(lane, chat, title);
            Chats[lane].Add(view);
        }

        return view;
    }

    private RoundView Round(int round)
    {
        var view = Rounds.FirstOrDefault(r => r.Round == round);
        if (view is null)
        {
            view = new RoundView(round);
            Rounds.Add(view);
        }

        return view;
    }
}
