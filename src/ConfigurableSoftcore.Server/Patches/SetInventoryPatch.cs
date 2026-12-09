using System.Reflection;
using SPTarkov.Common.Models.Logging;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Helpers.InRaid;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using ConfigurableSoftcore.Server.Services;

namespace ConfigurableSoftcore.Server.Patches;

[Injectable]
public class SetInventoryPatch : AbstractPatch
{
    private static SoftcoreDeathService? _deaths;
    private static ISptLogger<SetInventoryPatch>? _logger;

    public SetInventoryPatch(SoftcoreDeathService deaths, ISptLogger<SetInventoryPatch> logger)
    {
        _deaths = deaths;
        _logger = logger;
    }

    protected override MethodBase? GetTargetMethod()
        => typeof(InRaidHelper).GetMethod(nameof(InRaidHelper.SetInventory), BindingFlags.Instance | BindingFlags.Public);

    [PatchPrefix]
    public static void Prefix(MongoId sessionId, PmcData serverProfile, PmcData postRaidProfile, bool isSurvived, bool isTransfer)
    {
        try
        {
            _deaths?.BeforeSetInventory(sessionId, serverProfile, postRaidProfile, isSurvived, isTransfer);
        }
        catch (Exception ex)
        {
            _logger?.Error($"[ConfigurableSoftcore] {sessionId}: restoring gear failed, SPT's normal death rules apply this raid. {ex}");
        }
    }

    [PatchFinalizer]
    public static void Finalizer() => _deaths?.AfterSetInventory();
}
