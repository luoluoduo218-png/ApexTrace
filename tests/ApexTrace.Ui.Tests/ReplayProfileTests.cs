using ApexTrace.App.Controls;
using ApexTrace.Core;

namespace ApexTrace.Ui.Tests;

public sealed class ReplayProfileTests
{
    private static readonly RoadCrossSection Section = new(5, 5, Grade: .1, BankSlope: .2);

    private static TrackPoint Road(double x, RoadCrossSection? surface = null) =>
        new TrackPoint(900 + x, x, 0, 10 + .1 * x) { Surface = surface ?? Section };

    private static TrackPoint Car(double x, double time, double y = 2) =>
        new(50 + x, x, y, 10.5 + .1 * x, TimeSeconds: 500 + time);

    [Fact]
    public void ProfileTracksWorldSpaceAndReplayTimeIndependentlyOfRoadDistance()
    {
        var road = new ReplayRoadReference([Road(0), Road(10), Road(20)]);
        var profile = new ReplayProfileSeries(road, [Car(0, 0), Car(4, .125), Car(20, .5)], 500, .5);
        Assert.True(profile.HasProfile);
        Assert.Equal(1, profile.CoverageByTime, 6);
        Assert.Equal(10.4, profile.Minimum, 6);
        Assert.Equal(12.4, profile.Maximum, 6);
        var sample = profile.At(.625);
        Assert.Equal(62, sample.DistanceMeters);
        Assert.Equal(11.6, sample.ElevationMeters!.Value, 6);
        Assert.Equal(.1, sample.Grade);
        Assert.Equal(.2, sample.BankSlope);
    }

    [Fact]
    public void ProfileDoesNotReportSmoothedBankAsMeasuredOrDrawOffTrackHeight()
    {
        var section = Section with { BankSlope = null, DisplayBankSlope = .18 };
        var road = new ReplayRoadReference([Road(0, section), Road(20, section)]);
        var profile = new ReplayProfileSeries(road, [Car(1, 0), Car(6, .1), Car(8, .3, 6), Car(12, .5)], 500, .5);
        Assert.True(profile.HasProfile);
        Assert.Null(profile.At(.1).BankSlope);
        Assert.Null(profile.At(.5).ElevationMeters);
        Assert.Null(profile.At(.6).Grade);
        Assert.NotNull(profile.At(1).ElevationMeters);
    }

    [Fact]
    public void ProfileLeavesTimeGapsAndMissingStartOrEndPositionsBlank()
    {
        var road = new ReplayRoadReference([Road(0), Road(20)]);
        var profile = new ReplayProfileSeries(road, [Car(0, .5), Car(4, .75), Car(20, 2)], 500, 2.5);
        Assert.True(profile.HasProfile);
        Assert.Equal(.1, profile.CoverageByTime, 6);
        Assert.Null(profile.At(.1).ElevationMeters);
        Assert.NotNull(profile.At(.25).ElevationMeters);
        Assert.Null(profile.At(.5).ElevationMeters);
        Assert.Null(profile.At(.9).ElevationMeters);
    }

    [Fact]
    public void ProfileDoesNotJoinAcrossAnExplicitRoadGapEvenWhenSamplesAreClose()
    {
        var road = new ReplayRoadReference([Road(0), Road(5), Road(8, Section with { BreakBefore = true }), Road(20)]);
        var profile = new ReplayProfileSeries(road, [Car(1, 0), Car(4, .1), Car(9, .2), Car(15, .3)], 500, .3);
        Assert.True(profile.HasProfile);
        Assert.True(profile.Readings[2].BreakBefore);
        Assert.Equal(2d / 3, profile.CoverageByTime, 6);
        Assert.Null(profile.At(.5).ElevationMeters);
    }

    [Fact]
    public void HighRateCapture_LeavesA400MillisecondScoringGapBlank()
    {
        var road = new ReplayRoadReference([Road(0), Road(20)]);
        var path = Enumerable.Range(0, 31)
            .Select(i => Car(i * 0.5, i * 0.02 + (i > 15 ? 0.4 : 0))).ToArray();
        var series = new ReplayProfileSeries(road, path, 500, 1);
        Assert.Null(series.At(0.5).DistanceMeters);
        Assert.Equal(0.58, series.CoverageByTime, 6);
    }

    [Fact]
    public void MissingElevationIsNotPresentedAsAFlatRoad()
    {
        var section = Section with { HasElevation = false };
        var road = new ReplayRoadReference([Road(0, section), Road(15, section)]);
        var profile = new ReplayProfileSeries(road, [Car(4, 0), Car(8, .125)], 500, .125);
        Assert.False(profile.HasProfile);
        Assert.Null(profile.At(.5).ElevationMeters);
        Assert.Null(profile.At(.5).Grade);
        Assert.Equal(56, profile.At(.5).DistanceMeters);
        Assert.False(new ReplayProfileSeries(road, [], 0, 0).HasProfile);
    }
}
