namespace NeoHaptics;

[Flags]
internal enum GearContacts { None = 0, Center = 1, Left = 2, Right = 4 }

internal readonly record struct FlightData(
    double AirspeedKnots, double GroundSpeedKnots,
    bool OnGround, GearContacts Wheels, bool RetractableGear,
    double GearExtension, double FlapExtension,
    double VerticalFeetPerSecond, double TouchdownFeetPerSecond,
    bool StallWarning, double Shaker, double AngleOfAttack, double StallAngle, double LoadFactor = double.NaN)
{
    public bool WheelContact => Wheels != GearContacts.None;
}

internal readonly record struct EffectLevels(
    double Gear, double Touchdown, double Flaps, double Roll, double Stall, double Output,
    GearContacts TouchdownWheel);

internal sealed class Effects
{
    private readonly LandingFeedback _landing = new();
    private readonly MotorVibration _motor = new();
    private double? _stallSince;

    public void Reset()
    {
        _landing.Reset();
        _motor.Reset();
        _stallSince = null;
    }

    public EffectLevels Evaluate(FlightData data, Settings settings, double nowMs, bool motorAvailable = true)
    {
        double touchdown = _landing.Evaluate(data, settings.Touchdown, nowMs);

        double gear = 0;
        double flaps = 0;
        if (!data.OnGround)
        {
            if (data.RetractableGear || settings.GearWind.IncludeFixedGear)
            {
                double extension = data.RetractableGear ? data.GearExtension : 1;
                gear = Wind(settings.GearWind, data.AirspeedKnots, extension);
            }
            flaps = Wind(settings.FlapWind, data.AirspeedKnots, data.FlapExtension);
        }

        double roll = data.OnGround && data.WheelContact
            ? settings.GroundRoll.Limit * Math.Sqrt(Ramp(data.GroundSpeedKnots,
                settings.GroundRoll.MinimumKnots, settings.GroundRoll.FullKnots))
            : 0;
        double stall = Stall(data, settings.Stall, nowMs);
        double priority = touchdown + stall;
        double continuous = gear + flaps + roll;
        double backgroundScale = priority > 0 || _landing.IsBusy ? 0.3 : 1;
        double output = Math.Min(settings.GlobalMaximumPercent, priority + continuous * backgroundScale);
        EffectLevels levels = new(gear, touchdown, flaps, roll, stall, output, _landing.PlayingWheel);
        if (!motorAvailable)
        {
            _motor.Reset();
            return levels;
        }
        return levels with { Output = _motor.Apply(data, settings, levels, backgroundScale, nowMs) };
    }

    private double Stall(FlightData data, StallSettings settings, double nowMs)
    {
        if (data.OnGround || data.WheelContact || data.AirspeedKnots < settings.MinimumKnots || settings.Limit <= 0)
        {
            _stallSince = null;
            return 0;
        }

        double signal = Math.Max(data.StallWarning ? 1 : 0, ClampFraction(data.Shaker));
        double margin = settings.AngleMarginDegrees * (Math.PI / 180);
        if (margin > 0 && data.StallAngle is > 0.087 and < 0.785)
        {
            signal = Math.Max(signal, 0.65 * Ramp(data.AngleOfAttack, data.StallAngle - margin, data.StallAngle));
        }
        if (signal <= 0)
        {
            _stallSince = null;
            return 0;
        }

        _stallSince ??= nowMs;
        double phase = (nowMs - _stallSince.Value) % (settings.OnMilliseconds + settings.OffMilliseconds);
        return phase < settings.OnMilliseconds ? settings.Limit * signal : 0;
    }

    private static double Wind(SpeedSettings settings, double knots, double extension)
    {
        double speed = Ramp(knots, settings.MinimumKnots, settings.FullKnots);
        return settings.Limit * speed * speed * ClampFraction(extension);
    }

    private static double Ramp(double value, double minimum, double full) =>
        ClampFraction((value - minimum) / (full - minimum));

    private static double ClampFraction(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
}
