using ApexTrace.Core;

namespace ApexTrace.Core.Tests;

public sealed class TelemetryCadenceTests
{
    [Fact]
    public void NeverInventsMissingFramesAtCrossingsAndKeepsRealInterruptions()
    {
        var c = new TelemetryCadence().Add(40).Add(40.01).Add(40.02).Add(40.43).Add(40.44);
        Assert.Equal(1, c.Interruptions);
        Assert.Equal(.41, c.LongestIntervalSeconds, 8);
        Assert.Equal(4 / .44, c.RateHz, 8);
    }

    [Fact]
    public void ResetsAndRepeatedOrUnknownTimesCannotDistortTheRate()
    {
        var c = new TelemetryCadence();
        foreach (double t in new[] { 50, 50.01, 50.01, 0, .01, double.NaN, 20, 20.01, 120.01 })
            c = c.Add(t);
        Assert.Equal(100, c.RateHz, 8);
        Assert.Equal(1, c.Interruptions);
        Assert.Equal(100, c.LongestIntervalSeconds, 8);
    }

    [Fact]
    public void DoesNotCountQuarterSecondSamplingAsGaps()
    {
        var c = new TelemetryCadence().Add(0).Add(.25).Add(.5);
        Assert.Equal(0, c.Interruptions);
        Assert.Equal(4, c.RateHz);
    }
}
