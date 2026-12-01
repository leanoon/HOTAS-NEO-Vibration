using System.Text.Json;
using System.Text.Json.Serialization;

namespace NeoHaptics;

internal record EffectSettings
{
    public required bool Enabled { get; init; }
    public required double MaximumPercent { get; init; }
    public double Limit => Enabled ? MaximumPercent : 0;
}

internal record SpeedSettings : EffectSettings
{
    public required double MinimumKnots { get; init; }
    public required double FullKnots { get; init; }
}

internal sealed record GearSettings : SpeedSettings
{
    public required bool IncludeFixedGear { get; init; }
    public double ImpactPercent { get; init; } = 70;
    public int ExtensionFallMilliseconds { get; init; } = 200;
}

internal sealed record TouchdownSettings : EffectSettings
{
    public required double MinimumFeetPerSecond { get; init; }
    public required double FullFeetPerSecond { get; init; }
    public required int DurationMilliseconds { get; init; }
    public required int CooldownMilliseconds { get; init; }
}

internal sealed record StallSettings : EffectSettings
{
    public required double MinimumKnots { get; init; }
    public required double AngleMarginDegrees { get; init; }
    public required int OnMilliseconds { get; init; }
    public required int OffMilliseconds { get; init; }
}

internal sealed record Settings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public required double GlobalMaximumPercent { get; init; }
    public required string SimConnectDllPath { get; init; }
    public required string ThrustmasterBridgeDllPath { get; init; }
    public required GearSettings GearWind { get; init; }
    public required TouchdownSettings Touchdown { get; init; }
    public required SpeedSettings FlapWind { get; init; }
    public required SpeedSettings GroundRoll { get; init; }
    public required StallSettings Stall { get; init; }
    public string UiLanguage { get; init; } = "system";

    public static Settings Parse(string json)
    {
        Settings s = JsonSerializer.Deserialize<Settings>(json, JsonOptions)
            ?? throw new InvalidDataException("The configuration is empty.");
        Range(s.GlobalMaximumPercent, 0, 100, "globalMaximumPercent");
        foreach ((string name, EffectSettings effect) in new (string, EffectSettings)[]
        {
            ("gearWind", s.GearWind), ("touchdown", s.Touchdown), ("flapWind", s.FlapWind),
            ("groundRoll", s.GroundRoll), ("stall", s.Stall)
        })
        {
            Range(effect.MaximumPercent, 0, 100, $"{name}.maximumPercent");
            if (effect is SpeedSettings speed)
            {
                Range(speed.MinimumKnots, 0, 1000, $"{name}.minimumKnots");
                Range(speed.FullKnots, speed.MinimumKnots + 0.01, 1000, $"{name}.fullKnots");
            }
        }

        Range(s.GearWind.ImpactPercent, 0, 100, "gearWind.impactPercent");
        Range(s.GearWind.ExtensionFallMilliseconds, 0, int.MaxValue, "gearWind.extensionFallMilliseconds");
        Range(s.Touchdown.MinimumFeetPerSecond, 0, 100, "touchdown.minimumFeetPerSecond");
        Range(s.Touchdown.FullFeetPerSecond, s.Touchdown.MinimumFeetPerSecond + 0.01, 100, "touchdown.fullFeetPerSecond");
        Range(s.Touchdown.DurationMilliseconds, 40, 1500, "touchdown.durationMilliseconds");
        Range(s.Touchdown.CooldownMilliseconds, s.Touchdown.DurationMilliseconds, 10000, "touchdown.cooldownMilliseconds");
        Range(s.Stall.MinimumKnots, 0, 200, "stall.minimumKnots");
        Range(s.Stall.AngleMarginDegrees, 0, 8, "stall.angleMarginDegrees");
        Range(s.Stall.OnMilliseconds, 40, 1500, "stall.onMilliseconds");
        Range(s.Stall.OffMilliseconds, 0, 1500, "stall.offMilliseconds");
        if (s.UiLanguage is not ("system" or "zh" or "en"))
        {
            throw new InvalidDataException("uiLanguage must be system, zh, or en.");
        }
        if (!Path.IsPathFullyQualified(s.SimConnectDllPath) || !Path.IsPathFullyQualified(s.ThrustmasterBridgeDllPath))
        {
            throw new InvalidDataException("The SDK libraries need absolute paths.");
        }
        return s;
    }

    private static void Range(double value, double low, double high, string field)
    {
        if (!double.IsFinite(value) || value < low || value > high)
        {
            throw new InvalidDataException($"{field} must be between {low} and {high}.");
        }
    }
}
