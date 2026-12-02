using System.Text.Json.Nodes;

namespace NeoHaptics;

internal static class SelfTest
{
    public static void Run(Settings settings, string json, Action<string> log)
    {
        // Override the adjustable values so this check is independent of the user's tuning.
        settings = settings with
        {
            GlobalMaximumPercent = 50,
            GearWind = new() { Enabled = true, MaximumPercent = 15, MinimumKnots = 40, FullKnots = 130, IncludeFixedGear = false },
            FlapWind = new() { Enabled = true, MaximumPercent = 12, MinimumKnots = 40, FullKnots = 130 },
            GroundRoll = new() { Enabled = true, MaximumPercent = 25, MinimumKnots = 2, FullKnots = 70 },
            Touchdown = new() { Enabled = true, MaximumPercent = 45, MinimumFeetPerSecond = 1, FullFeetPerSecond = 9,
                DurationMilliseconds = 240, CooldownMilliseconds = 1400 },
            Stall = new() { Enabled = true, MaximumPercent = 40, MinimumKnots = 25, AngleMarginDegrees = 2,
                OnMilliseconds = 120, OffMilliseconds = 70 }
        };
        var engine = new Effects();
        FlightData air = new(135, 75, false, GearContacts.None, true, 1, 0.5, -5, 0, false, 0, 0, 0, 1);
        EffectLevels wind = engine.Evaluate(air, settings, 0, motorAvailable: false);
        Equal(15, wind.Gear, "gear upper limit");
        Equal(6, wind.Flaps, "flap extension scales wind");
        Equal(21, wind.Output, "gear and flap wind add together");
        Equal(18, engine.Evaluate(air, settings with { GlobalMaximumPercent = 18 }, 10).Output, "wind sum respects master cap");
        Equal(0, engine.Evaluate(air with { RetractableGear = false }, settings, 30).Gear, "fixed gear off by default");
        Equal(0, engine.Evaluate(air, settings with { GearWind = settings.GearWind with { MaximumPercent = 0 } }, 60).Gear,
            "zero cap disables effect");
        Equal(0, engine.Evaluate(air with { AirspeedKnots = 30 }, settings, 90).Flaps, "low speed flaps quiet");
        engine.Evaluate(air, settings, 850);

        FlightData wheels = air with { OnGround = true, Wheels = GearContacts.Left, TouchdownFeetPerSecond = -9 };
        Equal(0, engine.Evaluate(wheels, settings, 870).Touchdown, "touchdown samples shortly after contact");
        EffectLevels landing = engine.Evaluate(wheels, settings, 930);
        Equal(45, landing.Touchdown, "touchdown limit");
        Equal(25, landing.Roll, "roll limit");
        Equal(50, landing.Output, "global mix limit");
        Equal(0, landing.Gear + landing.Flaps, "no wind on the ground");
        Equal(25, engine.Evaluate(wheels, settings, 1170).Output, "touchdown expires");
        engine.Evaluate(air, settings, 1250);
        Equal(0, engine.Evaluate(wheels, settings, 1400).Touchdown, "bounce suppression");
        Equal(0, engine.Evaluate(wheels with { GroundSpeedKnots = 0 }, settings, 1600).Output, "parked quiet");
        Equal(0, engine.Evaluate(wheels with { Wheels = GearContacts.None }, settings, 1700).Roll, "roll requires wheel contact");
        engine.Reset();
        Equal(0, engine.Evaluate(wheels, settings, 1800).Touchdown, "no false touchdown on startup or resumption");
        CheckLandingOrder(air, settings.Touchdown);
        CheckPreview();
        CheckMotorVibration(air, settings);
        CheckSdkPacket();

        FlightData stall = air with { StallWarning = true };
        Equal(40, engine.Evaluate(stall, settings, 2500).Stall, "stall limit");
        Equal(0, engine.Evaluate(stall, settings, 2640).Stall, "stall pulse gap");
        Equal(40, engine.Evaluate(stall, settings, 2710).Stall, "stall pulse repeats");
        Equal(0, engine.Evaluate(air, settings, 2750).Stall, "stall clears");

        JsonNode editable = JsonNode.Parse(json, documentOptions: new()
        {
            AllowTrailingCommas = true,
            CommentHandling = System.Text.Json.JsonCommentHandling.Skip
        })!;
        editable["touchdown"]!["maximumPercent"] = 25;
        editable["gearWind"]!["impactPercent"] = 70;
        editable["gearWind"]!["extensionFallMilliseconds"] = 200;
        Equal(25, Settings.Parse(editable.ToJsonString()).Touchdown.Limit, "independent editable cap");
        GearSettings impactTuning = Settings.Parse(editable.ToJsonString()).GearWind;
        Equal(70, impactTuning.ImpactPercent, "gear impact strength is editable in JSON");
        Equal(200, impactTuning.ExtensionFallMilliseconds, "gear extension ramp is editable in JSON");
        string withComment = "// 保留已有注释\n" + json;
        string trayUpdate = StrengthSettings.Replace(withComment, new Dictionary<Strength, int>
        {
            [Strength.Global] = 43, [Strength.GroundRoll] = 29
        });
        Settings fromTray = Settings.Parse(trayUpdate);
        Equal(43, fromTray.GlobalMaximumPercent, "tray global limit");
        Equal(29, fromTray.GroundRoll.MaximumPercent, "tray surface roll limit");
        Equal(Settings.Parse(json).Touchdown.MaximumPercent, fromTray.Touchdown.MaximumPercent, "tray preserves other effects");
        if (!trayUpdate.StartsWith("// 保留已有注释\n", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Changing strength in the tray removed a JSON comment.");
        }
        editable["touchdown"]!["maximumPercent"] = 101;
        string defaultProfile = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-tuning.json"));
        editable["uiLanguage"] = "en";
        Settings restored = Settings.Parse(StrengthSettings.RestoreTuning(editable.ToJsonString(), defaultProfile));
        Equal(100, restored.GlobalMaximumPercent, "captured master default");
        Equal(22, restored.GearWind.MaximumPercent, "captured gear wind default");
        Equal(80, restored.GearWind.ImpactPercent, "restore resets gear impact strength");
        Equal(0, restored.GearWind.ExtensionFallMilliseconds, "restore resets gear impact ramp");
        Equal(100, restored.Touchdown.MaximumPercent, "restore repairs out-of-range tuning");
        Equal(18, restored.FlapWind.MaximumPercent, "captured flap wind default");
        Equal(40, restored.GroundRoll.MaximumPercent, "captured roll default");
        Equal(70, restored.Stall.MaximumPercent, "captured stall default");
        Check(restored.UiLanguage == "en" && restored.SimConnectDllPath == settings.SimConnectDllPath
            && restored.ThrustmasterBridgeDllPath == settings.ThrustmasterBridgeDllPath, "restore preserves language and DLL paths");
        string newLanguage = StrengthSettings.Replace(withComment, new Dictionary<Strength, int>(), "zh");
        Check(Settings.Parse(newLanguage).UiLanguage == "zh", "change language with no strength change");
        try
        {
            Settings.Parse(editable.ToJsonString());
            throw new InvalidOperationException("An out-of-range cap passed validation.");
        }
        catch (InvalidDataException)
        {
            log("PASS: direct SDK encoding, motor start and gear impacts, timed preview, wheel pulses, caps and mixing, defaults, language persistence, and JSON validation.");
        }
    }

    private static void CheckSdkPacket()
    {
        byte[] packet = Convert.FromHexString("4F07C8310405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F202122232425262728292A2B2C2D2E2F3031323334353637");
        byte[] expected = Convert.FromHexString("0DAF27D031604F921000E6390C4F0E0F101112130BED4090D7074FE6B2E4D0BFE4B849A1242526C828292A2BCC1ACDAC1361A9923066C9CA");
        NeoSdk.EncodePacket(packet, 1871, 12744);
        Check(packet.AsSpan().SequenceEqual(expected), "native SDK packet matches the driver-only reference");

        const ulong address = 0x000000B812345620;
        DateTime minuteEnd = new(2026, 12, 1, 23, 42, 59, DateTimeKind.Utc);
        uint tag = NeoSdk.CreateTag(address, minuteEnd);
        Check(tag == NeoSdk.CreateTag(address, minuteEnd.AddMilliseconds(999)),
            "SDK tag keeps the current second through the end of a minute");
        Check(tag != NeoSdk.CreateTag(address, minuteEnd.AddSeconds(1)),
            "SDK tag advances when the minute actually rolls over");
    }

    private static void CheckMotorVibration(FlightData air, Settings settings)
    {
        settings = settings with
        {
            GlobalMaximumPercent = 100,
            GearWind = settings.GearWind with { ImpactPercent = 70, ExtensionFallMilliseconds = 200 },
            FlapWind = settings.FlapWind with { MaximumPercent = 20 }
        };
        var engine = new Effects();
        FlightData clean = air with { GearExtension = 0, FlapExtension = 0 };
        FlightData flaps = clean with { FlapExtension = 0.9 };
        Equal(0, engine.Evaluate(clean, settings, 0).Output, "clean aircraft quiet");
        Equal(17, engine.Evaluate(clean with { FlapExtension = 0.85 }, settings, 100).Output, "flap kick waits until 18 percent");
        Equal(27, engine.Evaluate(flaps, settings, 200).Output, "flaps start once at 27 percent");
        Equal(27, engine.Evaluate(flaps, settings, 399).Output, "flap kick holds for 200 ms");
        Equal(18, engine.Evaluate(flaps, settings, 400).Output, "flaps return to calculated wind");
        Equal(17, engine.Evaluate(flaps with { FlapExtension = 0.85 }, settings, 470).Output, "flap retraction has no kick");
        Equal(18, engine.Evaluate(flaps, settings, 540).Output, "small threshold changes do not repeat the kick");
        Equal(0, engine.Evaluate(clean, settings, 650).Output, "stowed flaps stop");
        Equal(27, engine.Evaluate(flaps, settings, 850).Output, "flaps can start again after stopping");
        Equal(0, engine.Evaluate(clean, settings, 900).Output, "stowing cancels any remaining flap kick");

        engine.Reset();
        var lowerFlapLimit = settings with { FlapWind = settings.FlapWind with { MaximumPercent = 14 } };
        Equal(12.6, engine.Evaluate(flaps, lowerFlapLimit, 0).Output, "lower-limit flaps wait for their configured maximum");
        FlightData fullFlaps = flaps with { FlapExtension = 1 };
        Equal(27, engine.Evaluate(fullFlaps, lowerFlapLimit, 100).Output, "flaps can start at a configured maximum below 18 percent");
        Equal(14, engine.Evaluate(fullFlaps, lowerFlapLimit, 300).Output, "low flap limit is restored after the kick");
        engine.Reset();
        Equal(22, engine.Evaluate(fullFlaps, lowerFlapLimit with { GlobalMaximumPercent = 22 }, 0).Output,
            "flap kick respects the master cap");

        engine.Reset();
        engine.Evaluate(clean, settings, 0);
        Equal(70, engine.Evaluate(clean with { GearExtension = 0.02 }, settings, 100).Output, "gear movement starts with a mechanical impact");
        FlightData gear = clean with { GearExtension = 1 };
        Equal(70, engine.Evaluate(gear, settings, 200).Output, "gear peak holds for 100 ms");
        Equal(43, engine.Evaluate(gear, settings, 300).Output, "extension falls linearly after the peak");
        Equal(16, engine.Evaluate(gear, settings, 400).Output, "extension reaches the motor sustain level after 200 ms of decay");
        var strongerGear = settings with { GearWind = settings.GearWind with { MaximumPercent = 28 } };
        Equal(22, engine.Evaluate(gear, strongerGear, 650).Output, "extension follows the current wind during recovery");
        Equal(15, engine.Evaluate(gear, settings, 900).Output, "extension finishes following the current wind at 800 ms");
        Equal(7.5, engine.Evaluate(gear with { GearExtension = 0.5 }, settings, 2400).Output, "gear retraction fades until the gear is stowed");
        Equal(70, engine.Evaluate(clean, settings, 2600).Output, "fully stowed gear triggers the closing impact");
        Equal(70, engine.Evaluate(clean, settings, 2699).Output, "closing impact holds for 100 ms");
        Equal(0, engine.Evaluate(clean, settings, 2700).Output, "closing impact ends immediately after the hold");
        Equal(0.09, engine.Evaluate(clean with { GearExtension = 0.006 }, settings, 2750).Output,
            "gear position noise does not trigger another impact");

        engine.Reset();
        engine.Evaluate(flaps with { GearExtension = 1 }, settings, 0);
        Equal(70, engine.Evaluate(flaps, settings, 100).Output, "gear closure plays with the flaps extended");
        Equal(18, engine.Evaluate(flaps, settings, 200).Output, "gear closure cuts directly to remaining flap wind");

        engine.Reset();
        engine.Evaluate(clean, settings, 0);
        engine.Evaluate(clean with { GearExtension = 0.2 }, settings, 10);
        Equal(1.5, engine.Evaluate(clean with { GearExtension = 0.1 }, settings, 80).Output,
            "reversing extension cancels the opening curve");
        Equal(70, engine.Evaluate(clean, settings, 100).Output, "reversing still plays the closing impact when stowed");

        engine.Reset();
        var direct = settings with { GearWind = settings.GearWind with { ImpactPercent = 80, ExtensionFallMilliseconds = 0 } };
        engine.Evaluate(clean, direct, 0);
        Equal(80, engine.Evaluate(gear, direct, 10).Output, "configured impact strength applies to extension");
        Equal(80, engine.Evaluate(gear, direct, 109).Output, "skipping the ramp keeps the full extension hold");
        Equal(16, engine.Evaluate(gear, direct, 110).Output, "zero-length ramp switches straight to sustain");
        Equal(15.5, engine.Evaluate(gear, direct, 360).Output, "zero-length ramp keeps the 500 ms wind transition");
        Equal(15, engine.Evaluate(gear, direct, 610).Output, "zero-length ramp finishes at the current wind level");
        Equal(80, engine.Evaluate(clean, direct, 900).Output, "configured impact strength applies to retraction");
        Equal(80, engine.Evaluate(clean, direct, 999).Output, "the extension ramp setting does not shorten the closing hold");
        Equal(0, engine.Evaluate(clean, direct, 1000).Output, "the closing hold ends cleanly");

        engine.Reset();
        var limited = settings with { GlobalMaximumPercent = 18 };
        engine.Evaluate(clean, limited, 0);
        Equal(18, engine.Evaluate(gear, limited, 10).Output, "gear impact respects the master cap");
        Equal(0, engine.Evaluate(gear, limited with { GlobalMaximumPercent = 0 }, 50).Output, "master mute stops an impact immediately");
        Equal(0, engine.Evaluate(gear, settings with { GearWind = settings.GearWind with { MaximumPercent = 0 } }, 60).Output,
            "muting gear disables mechanical impacts");
        engine.Reset();
        Equal(18, engine.Evaluate(flaps, settings, 0, motorAvailable: false).Output, "unavailable hardware does not consume a kick");
        Equal(27, engine.Evaluate(flaps, settings, 50).Output, "flaps can start once the hardware is ready");

        engine.Reset();
        FlightData roll = clean with { OnGround = true, Wheels = GearContacts.Left, GroundSpeedKnots = 19 };
        Equal(26, engine.Evaluate(roll, settings, 0).Output, "low ground roll starts at 26 percent");
        Equal(12.5, engine.Evaluate(roll, settings, 80).Output, "ground roll resumes its calculated level");
        Equal(0, engine.Evaluate(roll with { GroundSpeedKnots = 0 }, settings, 100).Output, "stopping cancels ground roll");
    }

    private static void CheckLandingOrder(FlightData air, TouchdownSettings settings)
    {
        var landing = new LandingFeedback();
        landing.Evaluate(air, settings, 0);
        landing.Evaluate(air, settings, 810);
        FlightData mains = air with { OnGround = true, Wheels = GearContacts.Left | GearContacts.Right, TouchdownFeetPerSecond = -9 };
        landing.Evaluate(mains, settings, 830);
        double left = landing.Evaluate(mains, settings, 890);
        Check(landing.PlayingWheel == GearContacts.Left, "simultaneous mains start with a separate left pulse");
        Equal(0, landing.Evaluate(mains, settings, 1130), "pulse separation gap");
        double right = landing.Evaluate(mains, settings, 1185);
        Check(landing.PlayingWheel == GearContacts.Right, "second simultaneous main gets its own pulse");
        Equal(left, right, "equal impact on simultaneous mains");
        landing.Evaluate(mains, settings, 1425);
        FlightData all = mains with { Wheels = mains.Wheels | GearContacts.Center, VerticalFeetPerSecond = 0, LoadFactor = 1.5 };
        landing.Evaluate(all, settings, 1490);
        double center = landing.Evaluate(all, settings, 1550);
        Check(landing.PlayingWheel == GearContacts.Center && center > 0 && center < right, "later center contact plays a lighter pulse");
        landing.Evaluate(all, settings, 1790);
        landing.Evaluate(mains, settings, 1810);
        Equal(0, landing.Evaluate(all, settings, 1900), "center wheel bounce does not repeat");

        landing.Reset();
        landing.Evaluate(air, settings, 0);
        FlightData rightFirst = mains with { Wheels = GearContacts.Right, TouchdownFeetPerSecond = -3 };
        landing.Evaluate(rightFirst, settings, 830);
        double soft = landing.Evaluate(rightFirst, settings, 890);
        Check(landing.PlayingWheel == GearContacts.Right && soft > 0 && soft < right, "right can arrive first, and light contact is weaker");
        Equal(22.5, soft, "moderate impact ramps up with the stronger response curve");
        Equal(soft, landing.Evaluate(rightFirst, settings, 960), "touchdown holds its peak long enough to feel");
        Check(landing.Evaluate(rightFirst, settings, 1010) < soft, "touchdown fades after holding the peak");
    }

    private static void CheckPreview()
    {
        var preview = new VibrationPreview();
        preview.Play(60, 0);
        Check(preview.Read(10) == (false, 0), "disabled test rejects a preview command");
        preview.SetEnabled(true);
        Check(preview.Read(20) == (true, 0), "enabling the test does not start the motor");
        preview.Play(63, 30);
        Check(preview.Read(729) == (true, 63), "preview produces the requested percentage");
        Check(preview.Read(730) == (true, 0), "preview stops after 700 ms while the test stays enabled");
        preview.Play(140, 750);
        Check(preview.Read(751) == (true, 100), "preview caps raw output at 100 percent");
        preview.SetEnabled(false);
        Check(preview.Read(752) == (false, 0), "disabling the test immediately clears the pulse");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition)
        {
            throw new InvalidOperationException(name);
        }
    }

    private static void Equal(double expected, double actual, string check)
    {
        if (!double.IsFinite(actual) || Math.Abs(expected - actual) > 0.001)
        {
            throw new InvalidOperationException($"{check}: expected {expected}, got {actual}.");
        }
    }
}
