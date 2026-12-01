using Gannet.Research.Runs;

namespace Gannet.Research.Tests.Runs;

public class ArgumentMessagesTests
{
    [Fact]
    public void The_parameter_suffix_is_removed()
    {
        var e = new ArgumentException("Rounds must be 0 to 3.", "Rounds");
        Assert.Contains("(Parameter 'Rounds')", e.Message, StringComparison.Ordinal);
        Assert.Equal("Rounds must be 0 to 3.", ArgumentMessages.Of(e));
    }

    [Fact]
    public void A_message_without_a_parameter_is_unchanged()
    {
        Assert.Equal("Unknown thing.", ArgumentMessages.Of(new ArgumentException("Unknown thing.")));
    }
}
