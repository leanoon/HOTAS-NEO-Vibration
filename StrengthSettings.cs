using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NeoHaptics;

internal enum Strength { Global, GearWind, Touchdown, FlapWind, GroundRoll, Stall }

internal static class StrengthSettings
{
    private static readonly Dictionary<string, Strength> EffectKeys = new(StringComparer.Ordinal)
    {
        ["gearWind"] = Strength.GearWind,
        ["touchdown"] = Strength.Touchdown,
        ["flapWind"] = Strength.FlapWind,
        ["groundRoll"] = Strength.GroundRoll,
        ["stall"] = Strength.Stall
    };
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };
    private static readonly Field LanguageField = new(null, "uiLanguage");
    private static readonly string[] TuningSections = ["globalMaximumPercent", .. EffectKeys.Keys];

    public static double Read(Settings settings, Strength strength) => strength switch
    {
        Strength.Global => settings.GlobalMaximumPercent,
        Strength.GearWind => settings.GearWind.MaximumPercent,
        Strength.Touchdown => settings.Touchdown.MaximumPercent,
        Strength.FlapWind => settings.FlapWind.MaximumPercent,
        Strength.GroundRoll => settings.GroundRoll.MaximumPercent,
        Strength.Stall => settings.Stall.MaximumPercent,
        _ => throw new ArgumentOutOfRangeException(nameof(strength))
    };

    public static string Replace(string original, IReadOnlyDictionary<Strength, int> changes, string? language = null)
    {
        var fields = new Dictionary<Field, string>();
        if (changes.TryGetValue(Strength.Global, out int global))
        {
            fields.Add(new(null, "globalMaximumPercent"), global.ToString(CultureInfo.InvariantCulture));
        }
        foreach ((string name, Strength effect) in EffectKeys)
        {
            if (changes.TryGetValue(effect, out int percent))
            {
                fields.Add(new(name, "maximumPercent"), percent.ToString(CultureInfo.InvariantCulture));
            }
        }
        return Rewrite(original, fields, language);
    }

    public static string RestoreTuning(string original, string profile, string? language = null)
    {
        using JsonDocument defaults = JsonDocument.Parse(profile, DocumentOptions);
        var fields = new Dictionary<Field, string>();
        foreach (string name in TuningSections)
        {
            if (!defaults.RootElement.TryGetProperty(name, out JsonElement value))
            {
                throw new InvalidDataException($"The default tuning profile is missing {name}.");
            }
            fields.Add(new(null, name), value.GetRawText());
        }
        return Rewrite(original, fields, language, validateOriginal: false);
    }

    public static string Save(string path, Func<string, string> transform)
    {
        string original = File.ReadAllText(path);
        string edited = transform(original);
        if (edited == original)
        {
            return edited;
        }

        string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".neo-settings-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, edited);
            if (File.ReadAllText(path) != original)
            {
                throw new IOException("settings.json changed during save. Retry with the latest contents.");
            }
            File.Replace(temporary, path, null);
        }
        finally
        {
            File.Delete(temporary);
        }
        return edited;
    }

    private static string Rewrite(string original, Dictionary<Field, string> fields, string? language, bool validateOriginal = true)
    {
        if (validateOriginal)
        {
            Settings.Parse(original);
        }
        if (language is not null)
        {
            fields.Add(LanguageField, JsonSerializer.Serialize(language));
        }

        byte[] bytes = Encoding.UTF8.GetBytes(original);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new InvalidDataException("settings.json must contain one JSON object.");
        }
        int opening = (int)reader.BytesConsumed;
        string? section = null;
        var seen = new HashSet<Field>();
        var edits = new List<(int Start, int End, string Value)>();
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                continue;
            }
            int depth = reader.CurrentDepth;
            string property = reader.GetString()!;
            if (depth == 1)
            {
                section = property;
            }
            Field field = new(depth == 1 ? null : section, property);
            if (depth is not (1 or 2) || !fields.TryGetValue(field, out string? replacement))
            {
                continue;
            }
            if (!seen.Add(field) || !reader.Read())
            {
                throw new InvalidDataException($"Duplicate or incomplete setting {property}.");
            }
            int start = (int)reader.TokenStartIndex;
            reader.Skip();
            edits.Add((start, (int)reader.BytesConsumed, replacement));
        }
        if (language is not null && seen.Add(LanguageField))
        {
            edits.Insert(0, (opening, opening, $"{Environment.NewLine}  \"uiLanguage\": {fields[LanguageField]},"));
        }
        if (seen.Count != fields.Count)
        {
            throw new InvalidDataException("Could not locate the tuning fields in settings.json.");
        }

        int copied = 0;
        using var result = new MemoryStream(bytes.Length);
        foreach ((int start, int end, string value) in edits)
        {
            result.Write(bytes.AsSpan(copied, start - copied));
            result.Write(Encoding.UTF8.GetBytes(value));
            copied = end;
        }
        result.Write(bytes.AsSpan(copied));
        string edited = Encoding.UTF8.GetString(result.GetBuffer(), 0, (int)result.Length);
        Settings.Parse(edited);
        return edited;
    }

    private readonly record struct Field(string? Section, string Name);
}
