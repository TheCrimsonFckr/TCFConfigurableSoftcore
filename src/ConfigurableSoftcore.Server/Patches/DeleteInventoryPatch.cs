using System.Reflection;
using SPTarkov.Common.Models.Logging;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Helpers.InRaid;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using ConfigurableSoftcore.Server.Services;

namespace ConfigurableSoftcore.Server.Patches;

[Injectable]
public class DeleteInventoryPatch : AbstractPatch
{
    private static SoftcoreDeathService? _deaths;
    private static ISptLogger<DeleteInventoryPatch>? _logger;

    public DeleteInventoryPatch(SoftcoreDeathService deaths, ISptLogger<DeleteInventoryPatch> logger)
    {
        _deaths = deaths;
        _logger = logger;
    }

    protected override MethodBase? GetTargetMethod()
        => typeof(InRaidHelper).GetMethod(nameof(InRaidHelper.DeleteInventory), BindingFlags.Instance | BindingFlags.Public);

    [PatchPrefix]
    public static bool Prefix(PmcData pmcData, MongoId sessionId)
    {
        try
        {
            return _deaths?.TryDeleteInventory(pmcData, sessionId) != true;
        }
        catch (Exception ex)
        {
            _logger?.Error($"[ConfigurableSoftcore] {sessionId}: sparing kept gear failed, SPT's normal death rules apply this raid. {ex}");
            return true;
        }
    }
}
