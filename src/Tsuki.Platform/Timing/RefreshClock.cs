namespace Tsuki.Platform.Timing;

/// <summary>
/// A presentation deadline independent of the 60 Hz game clock. When the swap chain does
/// not pace the window, skip expired deadlines instead of presenting a burst after a stall.
/// </summary>
public sealed class RefreshClock
{
    private readonly long _frequency;
    private long _origin;
    private long _intervals;

    /// <summary>Use the same timestamp frequency as the fixed-step clock.</summary>
    public RefreshClock(long frequency)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frequency);
        _frequency = frequency;
    }

    /// <summary>Refresh target in hertz. The simulation always runs at its original rate.</summary>
    public double Rate { get; private set; } = 60;

    /// <summary>True on a high refresh display while the window is active.</summary>
    public bool High => Rate > 60;

    /// <summary>Rebase on a display change. Allow fractional display modes such as 119.88 Hz.</summary>
    public bool Update(float hz, long now)
    {
        // Allow a manual 61 Hz cap without treating a slightly fast 60 Hz display as high refresh.
        double rate = float.IsFinite(hz) && hz >= 60.5f ? Math.Min(240f, hz) : 60;
        if (Math.Abs(Rate - rate) < 0.01)
        {
            return false;
        }

        Rate = rate;
        _origin = now;
        _intervals = 0;
        return true;
    }

    /// <summary>Position between consecutive ticks. A delayed picture never extrapolates.</summary>
    public float Fraction(long now, long nextLogicTick) =>
        (float)Math.Clamp(1.0 - (nextLogicTick - now) * (60.0 / _frequency), 0.0, 1.0);

    /// <summary>Next software-paced presentation, based on the start of this pass.</summary>
    public long Next(long started)
    {
        long elapsed = (long)Math.Floor((started - _origin) * Rate / _frequency);
        _intervals = Math.Max(_intervals + 1, elapsed + 1);
        return _origin + (long)Math.Round(_intervals * _frequency / Rate);
    }
}
