using System.Reflection;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Helpers.InRaid;
using ConfigurableSoftcore.Server.Services;

namespace ConfigurableSoftcore.Server.Patches;

[Injectable]
public class RemoveFiRStatusPatch : AbstractPatch
{
    private static SoftcoreDeathService? _deaths;

    public RemoveFiRStatusPatch(SoftcoreDeathService deaths)
    {
        _deaths = deaths;
    }

    protected override MethodBase? GetTargetMethod()
        => typeof(InRaidHelper).GetMethod("RemoveFiRStatusFromItems", BindingFlags.Instance | BindingFlags.NonPublic);

    [PatchPrefix]
    public static bool Prefix() => _deaths?.PreserveFoundInRaidForThisCall != true;
}
