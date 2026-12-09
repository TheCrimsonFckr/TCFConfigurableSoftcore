using SPTarkov.Common.Models.Logging;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using ConfigurableSoftcore.Server.Config;
using ConfigurableSoftcore.Server.Patches;

namespace ConfigurableSoftcore.Server;

[Injectable(TypePriority = OnLoadOrder.PostLoad + 1)]
public class ModEntry(
    ISptLogger<ModEntry> logger,
    SoftcoreConfigService configService,
    SaveServer saveServer,
    LocationTable locationTable,
    SetInventoryPatch setInventoryPatch,
    RemoveFiRStatusPatch removeFiRStatusPatch,
    DeleteInventoryPatch deleteInventoryPatch,
    HandlePostRaidPmcPatch handlePostRaidPmcPatch) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var maps = DiscoverMaps();
        var cfg = configService.LoadOrCreate(maps);

        if (configService.LoadError is { } error)
        {
            logger.Warning(
                $"[ConfigurableSoftcore] Could not read {configService.ConfigPath} ({error}). " +
                "Using default settings until the file is fixed and the server is restarted.");
        }
        else
        {
            SyncProfiles(maps);
        }

        AbstractPatch[] patches = [handlePostRaidPmcPatch, setInventoryPatch, removeFiRStatusPatch, deleteInventoryPatch];

        try
        {
            foreach (var patch in patches)
                patch.Enable();
        }
        catch (Exception ex)
        {
            foreach (var patch in patches)
            {
                try
                {
                    patch.Disable();
                }
                catch (Exception disableEx)
                {
                    logger.Error($"[ConfigurableSoftcore] Could not undo {patch.GetType().Name}: {disableEx.Message}");
                }
            }

            logger.Error(
                $"[ConfigurableSoftcore] Could not patch SPT's raid-end handling, so this mod does nothing " +
                $"this session and deaths follow SPT's normal rules. {ex}");
            return Task.CompletedTask;
        }

        logger.Success(
            $"[ConfigurableSoftcore] Loaded. Enabled={cfg.Enabled} DefaultMode={cfg.DefaultMode} " +
            $"ProfileOverrides={cfg.ProfileOverrides.Count}");
        return Task.CompletedTask;
    }

    private List<string> DiscoverMaps()
    {
        var maps = new List<string>(SoftcoreConfigService.KnownMaps);

        try
        {
            var extra = new SortedSet<string>(StringComparer.Ordinal);

            foreach (var location in locationTable.GetDictionary().Values)
            {
                var locationBase = location?.Base;
                if (string.IsNullOrWhiteSpace(locationBase?.Id)) continue;

                var id = locationBase.Id.ToLowerInvariant();
                if (maps.Contains(id)) continue;

                if (locationBase.Enabled && locationBase.Locked != true)
                    extra.Add(id);
            }

            maps.AddRange(extra);
        }
        catch (Exception ex)
        {
            logger.Warning($"[ConfigurableSoftcore] Could not read the server's maps, so maps added by other mods are not listed: {ex.Message}");
        }

        return maps;
    }

    private void SyncProfiles(IReadOnlyList<string> maps)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var playerIds = new List<string>();

        foreach (var (id, profile) in saveServer.GetProfiles())
        {
            var username = profile.ProfileInfo?.Username;
            if (username?.StartsWith("headless_", StringComparison.OrdinalIgnoreCase) == true) continue;

            var key = id.ToString();
            playerIds.Add(key);
            names[key] = profile.CharacterData?.PmcData?.Info?.Nickname ?? username ?? string.Empty;
        }

        var sync = configService.SyncProfiles(playerIds, maps);
        var added = sync.AddedProfiles;
        if (!configService.NeedsSave) return;

        try
        {
            configService.Save(names);
        }
        catch (Exception ex)
        {
            logger.Error($"[ConfigurableSoftcore] Could not write {configService.ConfigPath}: {ex.Message}");
            return;
        }

        if (configService.MigratedRules > 0)
        {
            logger.Info(
                $"[ConfigurableSoftcore] Converted {configService.MigratedRules} profile rule(s) in config.jsonc " +
                "to a mode per map.");
        }

        if (sync.AddedMaps.Count > 0)
        {
            logger.Info(
                $"[ConfigurableSoftcore] Added map(s) {string.Join(", ", sync.AddedMaps)} to every profile in config.jsonc, " +
                $"set to DefaultMode ({configService.Current.DefaultMode}).");
        }

        if (added.Count > 0)
        {
            logger.Info(
                $"[ConfigurableSoftcore] Added {added.Count} profile(s) to config.jsonc with every map set to Vanilla: " +
                string.Join(", ", added.Select(id => names.TryGetValue(id, out var name) && name.Length > 0 ? name : id)));
        }
    }
}
