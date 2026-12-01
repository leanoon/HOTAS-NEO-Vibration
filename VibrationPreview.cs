namespace NeoHaptics;

internal sealed class VibrationPreview
{
    public const int PulseMilliseconds = 700;
    private Snapshot _request = new(false, 0, 0);

    public void SetEnabled(bool enabled) => Volatile.Write(ref _request, new(enabled, 0, 0));

    public void Play(int percent, long nowMs)
    {
        if (Volatile.Read(ref _request).Enabled)
        {
            Volatile.Write(ref _request, new(true, Math.Clamp(percent, 0, 100), nowMs + PulseMilliseconds));
        }
    }

    public (bool Enabled, int Percent) Read(long nowMs)
    {
        Snapshot request = Volatile.Read(ref _request);
        return (request.Enabled, request.Enabled && nowMs < request.UntilMs ? request.Percent : 0);
    }

    private sealed record Snapshot(bool Enabled, int Percent, long UntilMs);
}
