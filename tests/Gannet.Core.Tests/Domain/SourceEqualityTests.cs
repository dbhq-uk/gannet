using System.Text.Json;
using Gannet.Core.Domain;
using Gannet.Core.Json;

namespace Gannet.Core.Tests.Domain;

public class SourceEqualityTests
{
    private static Source Scored() =>
        new(new SourceId(1), new Uri("https://a.example/"), "A", "fake", "q", 0)
        {
            Score = new SourceScore(70, CredibilityLevel.High, ["HTTPS", "Academic or research path"]),
            Included = true,
            PageRead = true,
            Reader = "builtin",
        };

    [Fact]
    public void A_source_equals_itself_after_a_json_round_trip()
    {
        var source = Scored();

        var back = JsonSerializer.Deserialize<Source>(JsonSerializer.Serialize(source, GannetJson.Options), GannetJson.Options)!;

        Assert.Equal(source, back);
        Assert.Equal(source.GetHashCode(), back.GetHashCode());
    }

    [Fact]
    public void Scores_with_the_same_value_level_and_rules_are_equal_and_hash_alike()
    {
        var a = new SourceScore(50, CredibilityLevel.Medium, ["HTTPS"]);
        var b = new SourceScore(50, CredibilityLevel.Medium, new List<string> { "HTTPS" });

        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Theory]
    [InlineData(51, CredibilityLevel.Medium, "HTTPS")]
    [InlineData(50, CredibilityLevel.High, "HTTPS")]
    [InlineData(50, CredibilityLevel.Medium, "No HTTPS")]
    public void Scores_that_differ_in_value_level_or_rules_are_not_equal(int value, CredibilityLevel level, string rule)
    {
        Assert.NotEqual(new SourceScore(50, CredibilityLevel.Medium, ["HTTPS"]), new SourceScore(value, level, [rule]));
    }

    [Fact]
    public void Scores_with_rules_in_a_different_order_or_count_are_not_equal()
    {
        Assert.NotEqual(new SourceScore(50, CredibilityLevel.Medium, ["A", "B"]), new SourceScore(50, CredibilityLevel.Medium, ["B", "A"]));
        Assert.NotEqual(new SourceScore(50, CredibilityLevel.Medium, ["A"]), new SourceScore(50, CredibilityLevel.Medium, ["A", "B"]));
    }

    [Fact]
    public void A_score_is_not_equal_to_null()
    {
        Assert.False(new SourceScore(50, CredibilityLevel.Medium, []).Equals(null));
    }
}
