using Gannet.Core.Storage;
using Gannet.Core.Domain;
using Gannet.Research.Runs;

namespace Gannet.Research.Tests.Runs;

public class RunDtosTests
{
    private static RunRecord Record() => new()
    {
        Id = "r_x",
        Owner = "local",
        Question = "How do gannets dive?",
        Request = new ResearchRequest { Question = "How do gannets dive?", Owner = "local", MainModel = "scripted", Search = "fake", Readers = ["builtin"], Budget = new ResearchBudget() },
    };

    [Fact]
    public void With_no_base_address_there_are_no_links_rather_than_relative_ones()
    {
        Assert.Null(RunDtos.From(Record(), null, null, uiEnabled: true).Links);
    }

    [Fact]
    public void With_a_base_address_the_links_are_absolute()
    {
        var links = RunDtos.From(Record(), null, "https://gannet.example/", uiEnabled: true).Links!;
        Assert.Equal("https://gannet.example/api/runs/r_x", links.Self);
        Assert.Equal("https://gannet.example/runs/r_x", links.Live);
    }
}
