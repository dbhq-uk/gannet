using Gannet.Core.Configuration;
using Gannet.Core.Credibility;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Models;
using Gannet.Core.Storage;
using Gannet.Research.Prompts;
using Gannet.Research.Runs;
using Gannet.Research.Tests.Workflow;
using Gannet.TestSupport;
using Microsoft.Extensions.Options;

namespace Gannet.Research.Tests.Runs;

public sealed class PlanKnownTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    // The workflow's events reach the caller through a stream that can lag behind the steps. This holds the caller's
    // end of that stream shut, with no sleeps: the plan event is stuck, yet the extract step has started.
    [Fact]
    public async Task The_plan_is_known_to_the_caller_before_its_event_is_read_from_the_stream()
    {
        using var harness = new Harness(ResearchMode.Fixed, 0);
        var gate = new TaskCompletionSource();
        harness.ExtractGate = gate;
        var options = Options.Create(new GannetOptions { Budget = new ResearchBudget { MaxSearches = 3, ResultsPerSearch = 2, MaxPages = 6, MaxRounds = 0, MaxSections = 4 } });
        var runner = new ResearchRunner(
            new FakeChatClientFactory(harness.Model, new ModelCapabilities(8192, false)),
            new FakeServiceCatalog(harness.Search, harness.Reader),
            new CredibilityScorer(CredibilityRules.LoadDefault()),
            new PromptLibrary(null),
            new InMemoryBlobStore(),
            options,
            TimeProvider.System);
        var record = new RunRecord
        {
            Id = RunIds.New(),
            Owner = "local",
            Question = "How do gannets dive?",
            Request = new ResearchRequest { Question = "How do gannets dive?", Owner = "local", MainModel = "scripted", Search = "fake", Readers = ["builtin"], Budget = options.Value.Budget },
        };
        using var stop = new CancellationTokenSource();
        using var streamHeldShut = new ManualResetEventSlim();
        ResearchPlan? known = null;
        var delivered = new List<RunEvent>();

        var run = Task.Run(() => runner.RunAsync(
            record,
            resume: false,
            e =>
            {
                if (e is PlanReady)
                {
                    streamHeldShut.Wait(Limit);
                }

                lock (delivered)
                {
                    delivered.Add(e);
                }
            },
            stop.Token,
            p => known = p));

        await harness.World.ExtractStarted.Task.WaitAsync(Limit);
        Assert.NotNull(known);
        lock (delivered)
        {
            Assert.DoesNotContain(delivered, e => e is PlanReady);
        }

        await stop.CancelAsync();
        streamHeldShut.Set();
        await Assert.ThrowsAnyAsync<Exception>(() => run);
        gate.TrySetResult();
    }
}
