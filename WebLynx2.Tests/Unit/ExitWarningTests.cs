using WebLynx2;
using Xunit;

namespace WebLynx2.Tests.Unit;

public class ExitWarningTests
{
    [Fact]
    public void ServerRunningAndUnsavedChanges_MentionsBoth()
    {
        var text = MainWindow.GetExitWarning(serverRunning: true, hasUnsavedChanges: true);
        Assert.Contains("server is running", text);
        Assert.Contains("discard your changes", text);
    }

    [Fact]
    public void ServerRunningOnly_DoesNotMentionChanges()
    {
        var text = MainWindow.GetExitWarning(serverRunning: true, hasUnsavedChanges: false);
        Assert.Contains("server is running", text);
        Assert.DoesNotContain("unsaved", text);
    }

    [Fact]
    public void UnsavedChangesOnly_DoesNotMentionServer()
    {
        var text = MainWindow.GetExitWarning(serverRunning: false, hasUnsavedChanges: true);
        Assert.Contains("unsaved changes", text);
        Assert.DoesNotContain("server", text);
    }
}
