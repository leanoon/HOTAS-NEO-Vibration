namespace NeoHaptics;

internal sealed class LandingFeedback
{
    private const double AirborneArmMs = 700;
    private const double LandingWindowMs = 12000;
    private const double ImpactSampleMs = 60;
    private const double PauseBetweenWheelsMs = 55;
    private const double PeakHoldMaxMs = 80;
    private const double MinimumAudibleFraction = 0.20;
    private const double CenterWheelScale = 0.65;
    private static readonly GearContacts[] WheelOrder = [GearContacts.Left, GearContacts.Right, GearContacts.Center];

    private readonly Queue<Impact> _pending = new(3);
    private GearContacts _previousWheels;
    private GearContacts _firedWheels;
    private double? _airborneSince;
    private double? _landingAt;
    private double _lastDescent;
    private double _airborneTouchdownReading;
    private double _priorLoad = 1;
    private Impact? _playing;
    private double _pulseStarted;
    private double _nextPulseAt;

    public bool IsBusy => _playing is not null || _pending.Count > 0;
    public GearContacts PlayingWheel => _playing?.Wheel ?? GearContacts.None;

    public void Reset()
    {
        _previousWheels = _firedWheels = GearContacts.None;
        _airborneSince = _landingAt = null;
        _lastDescent = _airborneTouchdownReading = 0;
        _priorLoad = 1;
        ClearPulses();
    }

    public double Evaluate(FlightData data, TouchdownSettings settings, double now)
    {
        CollectContacts(data, settings, now);
        double load = double.IsFinite(data.LoadFactor) ? data.LoadFactor : _priorLoad;
        foreach (Impact impact in _pending)
        {
            if (now - impact.At <= ImpactSampleMs)
            {
                impact.PeakLoad = Math.Max(impact.PeakLoad, load);
                if (impact.FirstContact && double.IsFinite(data.TouchdownFeetPerSecond)
                    && data.TouchdownFeetPerSecond != impact.PreviousTouchdownSpeed)
                {
                    impact.PlaneTouchdownSpeed = Math.Abs(data.TouchdownFeetPerSecond);
                }
            }
        }
        _priorLoad = load;
        if (settings.Limit <= 0)
        {
            ClearPulses();
            return 0;
        }

        if (_playing is not null && now - _pulseStarted >= settings.DurationMilliseconds)
        {
            _playing = null;
            _nextPulseAt = now + PauseBetweenWheelsMs;
        }
        if (_playing is null && now >= _nextPulseAt && _pending.TryPeek(out Impact? next)
            && now - next.At >= ImpactSampleMs)
        {
            _playing = _pending.Dequeue();
            _pulseStarted = now;
        }
        if (_playing is not Impact active)
        {
            return 0;
        }

        // The whole-aircraft G spike is a local-in-time proxy for the wheel's impact.
        double loadImpact = Math.Max(0, active.PeakLoad - active.BaselineLoad) * 4;
        double speed = Math.Max(active.PlaneTouchdownSpeed ?? active.Descent, loadImpact);
        double measured = Math.Clamp((speed - settings.MinimumFeetPerSecond)
            / (settings.FullFeetPerSecond - settings.MinimumFeetPerSecond), 0, 1);
        double intensity = Math.Max(MinimumAudibleFraction, Math.Sqrt(measured));
        double gain = active.Wheel == GearContacts.Center ? CenterWheelScale : 1;
        // Give the motor time to develop a perceptible hit before tapering off.
        double hold = Math.Min(PeakHoldMaxMs, settings.DurationMilliseconds * 0.4);
        double fadeElapsed = Math.Max(0, now - _pulseStarted - hold);
        double envelope = 1 - fadeElapsed / (settings.DurationMilliseconds - hold);
        return settings.Limit * intensity * gain * envelope;
    }

    private void CollectContacts(FlightData data, TouchdownSettings settings, double now)
    {
        if (!data.OnGround && !data.WheelContact)
        {
            _airborneSince ??= now;
            _lastDescent = Descent(data.VerticalFeetPerSecond);
            _airborneTouchdownReading = data.TouchdownFeetPerSecond;
        }
        else if (data.WheelContact)
        {
            if (_airborneSince is double airborne && now - airborne >= AirborneArmMs
                && (_landingAt is null || now - _landingAt >= settings.CooldownMilliseconds))
            {
                _landingAt = now;
                _firedWheels = GearContacts.None;
                ClearPulses();
            }
            _airborneSince = null;

            if (_landingAt is double landed && now - landed <= LandingWindowMs)
            {
                GearContacts fresh = data.Wheels & ~_previousWheels & ~_firedWheels;
                foreach (GearContacts wheel in WheelOrder)
                {
                    if ((fresh & wheel) == 0)
                    {
                        continue;
                    }
                    bool firstFrame = now == landed;
                    double descent = firstFrame ? _lastDescent : Descent(data.VerticalFeetPerSecond);
                    _pending.Enqueue(new(wheel, now, firstFrame, descent, _priorLoad, _airborneTouchdownReading));
                }
                _firedWheels |= fresh;
            }
        }
        _previousWheels = data.Wheels;
    }

    private void ClearPulses()
    {
        _pending.Clear();
        _playing = null;
        _nextPulseAt = 0;
    }

    private static double Descent(double vertical) => double.IsFinite(vertical) ? Math.Max(0, -vertical) : 0;

    private sealed record Impact(GearContacts Wheel, double At, bool FirstContact, double Descent, double BaselineLoad,
        double PreviousTouchdownSpeed)
    {
        public double PeakLoad { get; set; } = BaselineLoad;
        public double? PlaneTouchdownSpeed { get; set; }
    }
}
