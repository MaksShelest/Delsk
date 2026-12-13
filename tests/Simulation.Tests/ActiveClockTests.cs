using Xunit;

public class ActiveClockTests
{
    [Fact]
    public void RestoreWaitPauseAndFreshWindows()
    {
        var clock = new ActiveClock(7000, 7300);
        Assert.Null(clock.Observe(0, 7000, "running").Average);
        for (int i = 1; i <= 30; i++)
            Assert.Null(clock.Observe(i, 7000 + i, "waiting-model").Last60);
        var paused = clock.Observe(31, 7030, "paused");
        Assert.Equal(30, paused.Waiting);
        Assert.Null(paused.Last30);
        Assert.Equal(new ActiveClock.Sample(7030, 29d / 30, null), clock.BeforePause);
        var resumed = clock.Observe(131, 7030, "running");
        Assert.Equal(100, resumed.Paused);
        Assert.Equal(30d / 31, resumed.Average);
        for (int i = 1; i <= 60; i++)
        {
            var rates = clock.Observe(131 + i, 7030 + i * 2, "running");
            if (i < 30) Assert.Null(rates.Eta);
            else Assert.Equal((270 - i * 2) / 2d, rates.Eta);
            if (i == 60) Assert.Equal(2d, rates.Last60);
        }
        for (int i = 192; i <= 221; i++)
        {
            var stale = clock.Observe(i, 7150, "waiting-model");
            if (i >= 196) Assert.Null(stale.Eta);
            if (i == 221) Assert.Equal(0d, stale.Last30);
        }
        Assert.Null(clock.Observe(222, 7151, "exporting").Eta);
        Assert.Null(clock.Observe(252, 7160, "running").Last30);
        clock.Observe(253, 7160, "paused");
        Assert.Null(clock.BeforePause);
    }
}
