using Gannet.Web.Components;

namespace Gannet.Web.Tests.Ui;

public class UiDatesTests
{
    [Theory]
    [InlineData(1, "1st")]
    [InlineData(2, "2nd")]
    [InlineData(3, "3rd")]
    [InlineData(4, "4th")]
    [InlineData(11, "11th")]
    [InlineData(12, "12th")]
    [InlineData(13, "13th")]
    [InlineData(21, "21st")]
    [InlineData(22, "22nd")]
    [InlineData(23, "23rd")]
    [InlineData(30, "30th")]
    public void The_day_carries_its_ordinal(int day, string expected) =>
        Assert.Equal($"{expected} December 2026", UiDates.Long(new DateTimeOffset(2026, 12, day, 9, 0, 0, TimeSpan.Zero)));
}
