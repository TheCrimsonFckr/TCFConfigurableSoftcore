using SPTarkov.Common.Models.Logging;
using SPTarkov.Reflection.Patching;
using ConfigurableSoftcore.Server.Config;
using ConfigurableSoftcore.Server.Patches;

namespace ConfigurableSoftcore.Server;

[Injectable(TypePriority = OnLoadOrder.PostLoad + 1)]
public class ModEntry(
    ISptLogger<ModEntry> logger,
    SoftcoreConfigService configService,
    SetInventoryPatch setInventoryPatch,
    RemoveFiRStatusPatch removeFiRStatusPatch,
    DeleteInventoryPatch deleteInventoryPatch,
    HandlePostRaidPmcPatch handlePostRaidPmcPatch) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var cfg = configService.LoadOrCreate();

        if (configService.LoadError is { } error)
        {
            logger.Warning(
                $"[ConfigurableSoftcore] Could not read {configService.ConfigPath} ({error}). " +
                "Using default settings until the file is fixed and the server is restarted.");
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
}
