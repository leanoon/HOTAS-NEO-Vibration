namespace NeoHaptics;

internal sealed class MotorVibration
{
    private const double StartPercent = 26;
    private const double FlapStartPercent = 27;
    private const double StartMilliseconds = 80;
    private const double FlapStartMilliseconds = 200;
    private const double StartThreshold = 12;
    private const double FlapStartThreshold = 18;
    private const double RearmThreshold = 10;
    private const double GearSustainPercent = 16;
    private const double GearHoldMilliseconds = 100;
    private const double GearTrackMilliseconds = 500;
    private const double GearStowedThreshold = 0.005;
    private const double GearDepartureThreshold = 0.01;

    private bool? _gearStowed;
    private double? _gearImpactAt;
    private double _gearTravelPeak;
    private double _previousFlapExtension;
    private bool _startRequested;
    private bool _motorMayBeSpinning;
    private double _startUntil;
    private double _startStrength;

    public void Reset()
    {
        _gearStowed = null;
        _gearImpactAt = null;
        _gearTravelPeak = 0;
        _previousFlapExtension = 0;
        _startRequested = false;
        _motorMayBeSpinning = false;
        _startUntil = 0;
        _startStrength = 0;
    }

    public double Apply(FlightData flight, Settings settings, EffectLevels levels, double backgroundScale, double nowMs)
    {
        double maximum = settings.GlobalMaximumPercent;
        double baseOutput = levels.Output;
        double output = GearOutput(flight, settings, levels, backgroundScale, nowMs);

        bool flapOnly = levels.Flaps > 0 && levels.Gear == 0 && levels.Roll == 0 && levels.Touchdown == 0 && levels.Stall == 0;
        bool retractingFlaps = flight.FlapExtension < _previousFlapExtension - 0.001;
        _previousFlapExtension = flight.FlapExtension;
        bool transient = levels.Touchdown > 0 || levels.Stall > 0;
        double threshold = _startRequested ? RearmThreshold : StartThreshold;
        double flapThreshold = Math.Min(FlapStartThreshold, settings.FlapWind.Limit);
        double flapRearmThreshold = Math.Min(RearmThreshold, flapThreshold * 0.8);
        bool flapReady = _startRequested ? levels.Flaps > flapRearmThreshold : levels.Flaps >= flapThreshold;
        bool wantsStart = baseOutput > 0 && (flapOnly ? flapReady : transient || baseOutput > threshold);
        double startStrength = flapOnly ? FlapStartPercent : StartPercent;
        if (wantsStart && !_startRequested && !_motorMayBeSpinning && output < startStrength && !(flapOnly && retractingFlaps))
        {
            _startStrength = startStrength;
            _startUntil = nowMs + (flapOnly ? FlapStartMilliseconds : StartMilliseconds);
        }
        _startRequested = wantsStart;
        if (!wantsStart || (_startStrength == FlapStartPercent && (!flapOnly || retractingFlaps)))
        {
            _startUntil = 0;
        }
        bool starting = nowMs < _startUntil;
        if (starting)
        {
            output = Math.Min(maximum, Math.Max(output, _startStrength));
        }

        // The SDK reports commanded strength. Estimate whether the motor can still be coasting.
        _motorMayBeSpinning = output >= StartPercent || (starting && output >= _startStrength)
            || (_motorMayBeSpinning && output >= RearmThreshold);
        return output;
    }

    private double GearOutput(FlightData flight, Settings settings, EffectLevels levels, double backgroundScale, double nowMs)
    {
        double normalOutput = levels.Output;
        double maximum = settings.GlobalMaximumPercent;
        GearSettings gear = settings.GearWind;
        if (gear.Limit <= 0 || gear.ImpactPercent <= 0 || maximum <= 0 || flight.OnGround || !flight.RetractableGear)
        {
            _gearStowed = null;
            _gearImpactAt = null;
            return normalOutput;
        }

        bool stowed = flight.GearExtension < (_gearStowed == true ? GearDepartureThreshold : GearStowedThreshold);
        if (_gearStowed.HasValue && stowed != _gearStowed.Value)
        {
            _gearImpactAt = nowMs;
            _gearTravelPeak = flight.GearExtension;
        }
        _gearStowed = stowed;
        if (_gearImpactAt is not double began)
        {
            return normalOutput;
        }

        double elapsed = nowMs - began;
        double peak = Math.Min(maximum, gear.ImpactPercent * backgroundScale);
        if (stowed && elapsed < GearHoldMilliseconds)
        {
            return Math.Max(normalOutput, peak);
        }

        double trackBegins = GearHoldMilliseconds + gear.ExtensionFallMilliseconds;
        _gearTravelPeak = Math.Max(_gearTravelPeak, flight.GearExtension);
        if (stowed || elapsed >= trackBegins + GearTrackMilliseconds || flight.GearExtension < _gearTravelPeak - GearStowedThreshold)
        {
            _gearImpactAt = null;
            return normalOutput;
        }

        // Keep any concurrent effect audible while temporarily shaping the gear response.
        double otherOutput = Math.Min(maximum, levels.Touchdown + levels.Stall + (levels.Flaps + levels.Roll) * backgroundScale);
        peak = Math.Max(otherOutput, peak);
        if (elapsed < GearHoldMilliseconds)
        {
            return peak;
        }

        double sustain = Math.Max(otherOutput, Math.Min(peak, GearSustainPercent * backgroundScale));
        if (elapsed < trackBegins)
        {
            double fall = (elapsed - GearHoldMilliseconds) / gear.ExtensionFallMilliseconds;
            return peak + (sustain - peak) * fall;
        }

        double track = (elapsed - trackBegins) / GearTrackMilliseconds;
        return sustain + (normalOutput - sustain) * track;
    }
}
