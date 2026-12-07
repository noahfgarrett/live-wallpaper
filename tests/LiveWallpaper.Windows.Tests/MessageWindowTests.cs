namespace LiveWallpaper.Windows.Tests;

[Collection(MessageWindowCollection.Name)]
public sealed class MessageWindowTests
{
    [Fact]
    public void FindRunning_FindsCreatedWindow()
    {
        WindowsOnly.Require();
        using var window = new MessageWindow(_ => { });

        Assert.Equal(window.Handle, MessageWindow.FindRunning());
    }

    [Fact]
    public void PostClose_DeliversCloseRequestedThroughMessageLoop()
    {
        WindowsOnly.Require();
        var events = new List<MessageWindowEvent>();
        using var window = new MessageWindow(e =>
        {
            events.Add(e);
            MessageWindow.Quit();
        });

        MessageWindow.PostClose(window.Handle);
        window.RunMessageLoop();

        Assert.Equal([MessageWindowEvent.CloseRequested], events);
    }

    [Fact]
    public void RequestCoverageCheck_ManyRequestsRaiseOneCheck()
    {
        WindowsOnly.Require();
        var events = new List<MessageWindowEvent>();
        using var window = new MessageWindow(events.Add);

        for (var i = 0; i < 5; i++)
        {
            window.RequestCoverageCheck();
        }
        TestWindows.PumpUntil(() => false, TimeSpan.FromMilliseconds(600));

        Assert.Equal([MessageWindowEvent.CoverageCheckDue], events);
    }

    [Fact]
    public void RequestCoverageCheck_AfterACheckRaisesAnother()
    {
        WindowsOnly.Require();
        var events = new List<MessageWindowEvent>();
        using var window = new MessageWindow(events.Add);

        window.RequestCoverageCheck();
        Assert.True(TestWindows.PumpUntil(() => events.Count == 1, TimeSpan.FromSeconds(5)));
        window.RequestCoverageCheck();

        Assert.True(TestWindows.PumpUntil(() => events.Count == 2, TimeSpan.FromSeconds(5)));
    }
}
