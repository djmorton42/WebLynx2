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
}
