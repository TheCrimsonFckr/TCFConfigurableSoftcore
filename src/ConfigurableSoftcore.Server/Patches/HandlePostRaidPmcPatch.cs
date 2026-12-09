using System.Reflection;
using SPTarkov.Common.Models.Logging;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Services.InRaid;
using ConfigurableSoftcore.Server.Services;

namespace ConfigurableSoftcore.Server.Patches;

[Injectable]
public class HandlePostRaidPmcPatch : AbstractPatch
{
    private static SoftcoreDeathService? _deaths;
    private static ISptLogger<HandlePostRaidPmcPatch>? _logger;

    public HandlePostRaidPmcPatch(SoftcoreDeathService deaths, ISptLogger<HandlePostRaidPmcPatch> logger)
    {
        _deaths = deaths;
        _logger = logger;
    }

    protected override MethodBase? GetTargetMethod()
        => typeof(LocationLifecycleService).GetMethod("HandlePostRaidPmc", BindingFlags.Instance | BindingFlags.NonPublic);

    [PatchPrefix]
    public static void Prefix(MongoId sessionId, SptProfile fullServerProfile, bool isSurvived, bool isTransfer,
        EndLocalRaidRequestData request, string locationName)
    {
        try
        {
            _deaths?.BeforeHandlePostRaidPmc(sessionId, fullServerProfile?.CharacterData?.PmcData, isSurvived,
                isTransfer, request, locationName);
        }
        catch (Exception ex)
        {
            _logger?.Error($"[ConfigurableSoftcore] {sessionId}: reading the raid's map failed, the default mode applies this raid. {ex}");
        }
    }
}
