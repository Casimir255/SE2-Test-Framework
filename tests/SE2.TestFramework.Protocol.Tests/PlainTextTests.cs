using SE2.TestFramework.Agent;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

public class PlainTextTests
{
    [Fact]
    public void Names_match_with_the_space_people_type()
    {
        Assert.Equal("Battery 1.5 m", "Battery 1.5\u00A0m".Plain());
        Assert.True(PlainText.SameName("Battery 1.5\u00A0m", "battery 1.5 m"));
        Assert.True(PlainText.SameName("Battery 1.5 m", "Battery 1.5\u00A0m"));
        Assert.True(PlainText.HasPart("Battery 1.5\u00A0m", "1.5 M"));
        Assert.False(PlainText.SameName(null, "a"));
        var battery = new ItemType { Id = Guid.NewGuid().ToString(), Name = "B150", DisplayName = "Battery 1.5\u00A0m" };
        Assert.Same(battery, ItemNames.Resolve([battery], "Battery 1.5 m"));
    }
}
