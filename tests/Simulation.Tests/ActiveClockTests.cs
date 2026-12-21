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

    [Fact]
    public void ExportDoesNotReplaceSimulationRatesWithZeros()
    {
        var clock = new ActiveClock(0, 120);
        for (int i = 0; i < 60; i++) clock.Observe(i, i * 2, "running");
        var first = clock.Observe(60, 120, "exporting");
        Assert.Equal(2, first.Last30);
        Assert.Equal(2, first.Last60);
        Assert.Null(first.Eta);
        for (int i = 61; i < 180; i++) clock.Observe(i, 120, "exporting");
        var final = clock.Observe(180, 120, "completed");
        Assert.Equal(180, final.Active);
        Assert.Equal(60, clock.SimulationSeconds);
        Assert.Equal(120, clock.ExportSeconds);
        Assert.Equal(2, final.Average);
        Assert.Equal(2, final.Last30);
        Assert.Equal(2, final.Last60);
        Assert.Equal(0, final.Stalled);
        Assert.Null(final.Eta);
    }

    [Fact]
    public void SavingKeepsWindowsAndShortRunsDoNotAcquireSpuriousSamples()
    {
        var clock = new ActiveClock(0, 100);
        clock.Observe(0, 0, "model-preflight");
        for (int i = 0; i < 30; i++) clock.Observe(10 + i, i, "running");
        Assert.Equal(1, clock.Observe(40, 30, "checkpointing").Last30);
        var resumed = clock.Observe(120, 30, "running");
        Assert.Equal(80, clock.CheckpointSeconds);
        Assert.Equal(120, resumed.Active);
        Assert.Equal(1, resumed.Last30);
        Assert.Null(resumed.Last60);
        Assert.Equal(70, resumed.Eta);
        clock.Observe(121, 31, "cancelled");
        clock.Observe(123, 31, "exporting");
        var stopped = clock.Observe(243, 31, "cancelled");
        Assert.Equal(31, clock.SimulationSeconds);
        Assert.Equal(1, stopped.Average);
        Assert.Null(stopped.Last60);
        Assert.Null(stopped.Eta);
    }

    [Fact]
    public void ForecastAdaptsToChangesAndIgnoresOneSlowBlock()
    {
        var trend = new CostTrend(0);
        for (int i=1;i<=8;i++) trend.Observe(i*500,10*i+i*i);
        Assert.Equal("slowing",trend.Trend);
        Assert.InRange(trend.Estimate(4000,4000,.05),230,300);
        trend.Reset(4000,0);
        for (int i=1;i<=25;i++) trend.Observe(4000+i*500,10*i+(i>=22?60:0));
        Assert.Equal(20,trend.Count);
        Assert.InRange(trend.Estimate(16500,5000,.02),99,101);
        trend.Observe(17000,330);
        trend.Observe(17500,350);
        Assert.Equal(2,trend.Count);
        Assert.InRange(trend.Estimate(17500,5000,.04),199,201);
    }

    [Fact]
    public void OnlyFuturePeriodicSavesAreCounted()
    {
        var clock=new ActiveClock(500,2500,500);
        for (int i=0;i<50;i++) clock.Observe(i,500+10*i,"running");
        clock.Observe(50,1000,"checkpointing");
        var sample=clock.Observe(54,1000,"running");
        Assert.Equal(8,clock.SaveEstimate);
        Assert.Equal(158,sample.Eta);
        Assert.Null(clock.Observe(54,1000,"paused").Eta);
        Assert.Equal(0,clock.Samples);
        Assert.Null(clock.Observe(300,1000,"running").Eta);
    }
}
