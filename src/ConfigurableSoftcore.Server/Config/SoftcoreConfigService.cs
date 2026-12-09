using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ConfigurableSoftcore.Server.Config;

[Injectable(InjectionType.Singleton)]
public sealed class SoftcoreConfigService
{
    public static readonly IReadOnlyList<string> KnownMaps =
    [
        "bigmap", "woods", "factory4_day", "factory4_night", "interchange", "rezervbase", "shoreline",
        "laboratory", "lighthouse", "tarkovstreets", "sandbox", "sandbox_high", "labyrinth"
    ];

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly string _path;
    private readonly JsonSerializerOptions _opts;

    public SoftcoreConfig Current { get; private set; } = new();

    public string? LoadError { get; private set; }

    public string ConfigPath => _path;

    public bool NeedsSave { get; private set; }

    public int MigratedRules { get; private set; }

    public SoftcoreConfigService()
    {
        var modDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".";
        _path = Path.Combine(modDir, "config.jsonc");

        _opts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };
    }

    public SoftcoreConfig LoadOrCreate()
    {
        LoadError = null;
        NeedsSave = false;
        MigratedRules = 0;

        if (!File.Exists(_path))
        {
            Current = new SoftcoreConfig();
            NeedsSave = true;
            return Current;
        }

        try
        {
            var text = File.ReadAllText(_path, Encoding.UTF8);
            var documentOptions = new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            };

            using (var document = JsonDocument.Parse(text, documentOptions))
            {
                if (FindDuplicateKey(document.RootElement) is { } duplicate)
                {
                    LoadError = $"\"{duplicate}\" appears more than once";
                    Current = new SoftcoreConfig();
                    return Current;
                }
            }

            var root = JsonNode.Parse(text, null, documentOptions);

            if (root is JsonObject obj)
            {
                MigratedRules = MigrateLegacyRules(obj);
                NeedsSave = MigratedRules > 0;
            }

            Current = root?.Deserialize<SoftcoreConfig>(_opts) ?? new SoftcoreConfig();
        }
        catch (JsonException ex)
        {
            LoadError = ex.LineNumber is { } line
                ? $"line {line + 1}, column {(ex.BytePositionInLine ?? 0) + 1}: {ex.Message}"
                : ex.Message;
            Current = new SoftcoreConfig();
            NeedsSave = false;
        }
        catch (Exception ex)
        {
            LoadError = ex.Message;
            Current = new SoftcoreConfig();
            NeedsSave = false;
        }

        Normalise(Current);
        return Current;
    }

    /// <summary>
    /// Converts rules written for 1.x, where a rule had one "Mode" and "Maps" held true/false,
    /// into a mode per map: true becomes the rule's Mode, false becomes DefaultMode, and a rule
    /// with no Maps (which applied everywhere) gets its Mode on every known map.
    /// </summary>
    private static int MigrateLegacyRules(JsonObject root)
    {
        if (FindValue(root, "ProfileOverrides") is not JsonObject overrides) return 0;

        var defaultMode = FindValue(root, "DefaultMode")?.GetValueKind() == JsonValueKind.String
            ? FindValue(root, "DefaultMode")!.GetValue<string>()
            : nameof(RestoreMode.Vanilla);

        var migrated = 0;

        foreach (var (_, ruleNode) in overrides)
        {
            if (ruleNode is not JsonObject rule) continue;

            var modeKey = FindKey(rule, "Mode");
            var mapsKey = FindKey(rule, "Maps");
            var maps = mapsKey is null ? null : rule[mapsKey] as JsonObject;
            var hasBoolMaps = maps?.Any(kv => kv.Value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False) == true;

            if (modeKey is null && !hasBoolMaps) continue;

            var ruleMode = modeKey is not null && rule[modeKey]?.GetValueKind() == JsonValueKind.String
                ? rule[modeKey]!.GetValue<string>()
                : nameof(RestoreMode.Vanilla);

            var converted = new JsonObject();

            if (maps is null || maps.Count == 0)
            {
                foreach (var map in KnownMaps)
                    converted[map] = ruleMode;
            }
            else
            {
                foreach (var (map, value) in maps)
                {
                    converted[map] = value?.GetValueKind() switch
                    {
                        JsonValueKind.True => ruleMode,
                        JsonValueKind.False => defaultMode,
                        _ => value?.DeepClone()
                    };
                }
            }

            if (modeKey is not null) rule.Remove(modeKey);
            if (mapsKey is not null) rule.Remove(mapsKey);
            rule["Maps"] = converted;
            migrated++;
        }

        return migrated;
    }

    private static string? FindDuplicateKey(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name)) return property.Name;
                if (FindDuplicateKey(property.Value) is { } nested) return nested;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (FindDuplicateKey(item) is { } nested) return nested;
        }

        return null;
    }

    private static string? FindKey(JsonObject obj, string name)
        => obj.Select(kv => kv.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

    private static JsonNode? FindValue(JsonObject obj, string name)
        => FindKey(obj, name) is { } key ? obj[key] : null;

    /// <summary>
    /// System.Text.Json deserialises dictionaries with a case-sensitive comparer regardless of
    /// PropertyNameCaseInsensitive (that option only covers object properties, not dictionary
    /// keys) - rebuild both dictionaries case-insensitively so "Shoreline" in config.jsonc still
    /// matches the lowercase map ids SPT actually uses.
    /// </summary>
    private static void Normalise(SoftcoreConfig cfg)
    {
        cfg.ProfileOverrides = new Dictionary<string, ProfileRule>(cfg.ProfileOverrides, StringComparer.OrdinalIgnoreCase);

        foreach (var rule in cfg.ProfileOverrides.Values)
            rule.Maps = new Dictionary<string, RestoreMode>(rule.Maps ?? [], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Adds a rule with every known map set to Vanilla for each profile id not already
    /// in ProfileOverrides. Returns the ids added.</summary>
    public List<string> AddMissingProfiles(IEnumerable<string> profileIds)
    {
        var added = new List<string>();
        if (LoadError is not null) return added;

        foreach (var id in profileIds)
        {
            if (string.IsNullOrEmpty(id) || Current.ProfileOverrides.ContainsKey(id)) continue;

            var rule = new ProfileRule();
            foreach (var map in KnownMaps)
                rule.Maps[map] = RestoreMode.Vanilla;

            Current.ProfileOverrides[id] = rule;
            added.Add(id);
        }

        if (added.Count > 0) NeedsSave = true;
        return added;
    }

    /// <summary>
    /// Mode for a given profile on a given map: the map's entry in that profile's rule, or
    /// DefaultMode when the profile has no rule or its rule leaves the map out.
    /// </summary>
    public RestoreMode ResolveMode(string profileId, string? map)
    {
        if (map is not null
            && Current.ProfileOverrides.TryGetValue(profileId, out var rule)
            && rule.Maps.TryGetValue(map, out var mode))
        {
            return mode;
        }

        return Current.DefaultMode;
    }

    public void Save(IReadOnlyDictionary<string, string> profileNames)
    {
        if (LoadError is not null) return;

        var temp = _path + ".tmp";
        File.WriteAllText(temp, BuildConfigText(Current, profileNames), Utf8NoBom);
        File.Move(temp, _path, overwrite: true);
        NeedsSave = false;
    }

    private static string BuildConfigText(SoftcoreConfig cfg, IReadOnlyDictionary<string, string> profileNames)
    {
        var sb = new StringBuilder();
        sb.Append(HeaderText);
        sb.Append($"  \"Enabled\": {Bool(cfg.Enabled)},\n");
        sb.Append($"  \"Debug\": {Bool(cfg.Debug)},\n\n");
        sb.Append(PreserveFoundInRaidText);
        sb.Append($"  \"PreserveFoundInRaid\": {Bool(cfg.PreserveFoundInRaid)},\n\n");
        sb.Append(NotifyPlayerText);
        sb.Append($"  \"NotifyPlayer\": {Bool(cfg.NotifyPlayer)},\n\n");
        sb.Append(StripInsuranceText);
        sb.Append($"  \"StripInsuranceForKeptItems\": {Bool(cfg.StripInsuranceForKeptItems)},\n\n");
        sb.Append(DefaultModeText);
        sb.Append($"  \"DefaultMode\": {Str(cfg.DefaultMode.ToString())},\n\n");
        sb.Append(ProfileOverridesText);
        sb.Append("  \"ProfileOverrides\": {");

        var first = true;
        foreach (var (id, rule) in cfg.ProfileOverrides)
        {
            sb.Append(first ? "\n" : ",\n");
            first = false;

            if (profileNames.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name))
                sb.Append($"    // {name.ReplaceLineEndings(" ")}\n");

            sb.Append($"    {Str(id)}: {{\n");
            sb.Append("      \"Maps\": {");

            var firstMap = true;
            foreach (var (map, mode) in rule.Maps)
            {
                sb.Append(firstMap ? "\n" : ",\n");
                firstMap = false;
                sb.Append($"        {Str(map.ToLowerInvariant())}: {Str(mode.ToString())}");
            }

            sb.Append(firstMap ? "}\n" : "\n      }\n");
            sb.Append("    }");
        }

        sb.Append(first ? "}\n" : "\n  }\n");
        sb.Append("}\n");
        return sb.ToString();

        static string Bool(bool value) => value ? "true" : "false";
        static string Str(string value) => JsonSerializer.Serialize(value);
    }

    private const string HeaderText = """
    {
      // Modes:
      //   "Vanilla"        - SPT default: lose all equipment on death.
      //   "KeepEverything" - nothing is lost on death.
      //   "KeepGearOnly"   - keep the gear entered with (weapons, armor, and the
      //                      pockets/rig/backpack containers themselves); anything
      //                      stored inside those containers is always lost.
      //   "KeepEntryItems" - keep everything entered with, including pockets/rig/
      //                      backpack contents; only items picked up during the
      //                      raid are lost.

    """;

    private const string PreserveFoundInRaidText = """
      // SPT clears the Found in Raid flag from everything on death, even items this mod
      // keeps. Set true to let kept/restored items keep their FiR tag (so they can still be
      // flea-sold as if you'd extracted with them).

    """;

    private const string NotifyPlayerText = """
      // Sends the player an in-game system mail (standard SPT notification popup + sound)
      // summarising what was kept, whenever this mod actively restores gear.

    """;

    private const string StripInsuranceText = """
      // Removes kept items from the profile's insurance so insurance doesn't also mail back a
      // duplicate of anything this mod already restored.

    """;

    private const string DefaultModeText = """
      // Used for any profile not listed below, and for any map a listed profile leaves out.

    """;

    private const string ProfileOverridesText = """
      // Per-profile rules, keyed by profile id - the filename (without ".json") of that
      // profile under user/profiles/ on the server. Each map has its own mode.
      // Every profile on the server (except Fika headless profiles) is added here when the
      // server starts, with every map set to "Vanilla". The server rewrites this file when it
      // adds a profile, so only these comments and the profile names are kept.

    """;
}
