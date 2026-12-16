using WebLynx2.Models;
using Xunit;

namespace WebLynx2.Tests.Unit;

public class ViewPropertyRowTests
{
    [Fact]
    public void IntegerValue_Null_KeepsLastValueUntilANewNumberIsEntered()
    {
        var row = new ViewPropertyRow("videoDelayMs", "500", ViewPropertyType.Integer, null);

        row.IntegerValue = null;
        Assert.Equal("500", row.Value);

        row.IntegerValue = 750;
        Assert.Equal("750", row.Value);
    }

    [Fact]
    public void EnumValue_IgnoresNullAndUnknownSelections()
    {
        var row = new ViewPropertyRow("sortOrder", "place", ViewPropertyType.Enum, null, ["place", "lane"], "help");

        Assert.Equal("place", row.EnumValue);
        row.EnumValue = null;
        Assert.Equal("place", row.Value);
        row.EnumValue = "bogus";
        Assert.Equal("place", row.Value);
        row.EnumValue = "lane";
        Assert.Equal("lane", row.Value);
        Assert.True(row.IsEnumType);
        Assert.True(row.HasHelp);
    }

    [Fact]
    public void Help_BlankIsTreatedAsNone()
    {
        var row = new ViewPropertyRow("k", "v", ViewPropertyType.String, null, help: "  ");

        Assert.Null(row.Help);
        Assert.False(row.HasHelp);
        Assert.Null(row.EnumValue);
    }
}
