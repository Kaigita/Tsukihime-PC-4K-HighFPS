using Tsuki.Launcher.Core;

namespace Tsuki.Tests.Synthetic.Launcher;

public sealed class LauncherFitTests
{
    [Theory]
    [InlineData(3840, 2064, 2.0)]
    [InlineData(1920, 1032, 1.5)]
    [InlineData(1920, 984, 2.0)]
    [InlineData(1366, 708, 1.25)]
    [InlineData(1280, 672, 1.0)]
    [InlineData(1280, 660, 1.25)]
    [InlineData(1024, 720, 1.25)]
    [InlineData(800, 552, 1.0)]
    public void AllPagesAndTheFooterFitInsideTheAvailableArea(int pixelsWide, int pixelsHigh, double dpi)
    {
        double w = pixelsWide / dpi;
        double h = pixelsHigh / dpi;
        LauncherFit fit = LauncherFit.ForWorkArea(w, h, 1200, 780);
        Assert.InRange(fit.Width, 1, w - 24);
        Assert.InRange(fit.Height, 1, h - 24);
        Assert.InRange(fit.Scale, 0.5, 1);
        Assert.True(fit.Width / fit.Scale >= 959.99);
        Assert.True(fit.Height / fit.Scale >= 599.99);
        if (w >= 984 && h >= 624)
        {
            Assert.Equal(1, fit.Scale);
        }
    }

    [Fact]
    public void NoUpscalingOnALargeScreen()
    {
        LauncherFit fit = LauncherFit.ForWorkArea(3840, 2100, 1200, 780);
        Assert.Equal((1200.0, 780.0, 1.0), (fit.Width, fit.Height, fit.Scale));
        Assert.Equal(1, new LauncherFit(960, 600).Scale);
    }
}
