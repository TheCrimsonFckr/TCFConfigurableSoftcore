using System.Collections.Concurrent;

namespace ConfigurableSoftcore.Server.Services;

/// <summary>
/// Hands off the current raid's map name from <see cref="SoftcoreDeathService.BeforeHandlePostRaidPmc"/>
/// to <see cref="SoftcoreDeathService.BeforeSetInventory"/> - InRaidHelper.SetInventory/DeleteInventory
/// don't receive the map, only LocationLifecycleService.HandlePostRaidPmc does, so this bridges the
/// two patched methods for the one raid-end request.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class RaidMapState
{
    private readonly ConcurrentDictionary<string, string> _maps = new();

    public void SetMap(string sessionId, string map)
        => _maps[sessionId] = map;

    public bool TryConsumeMap(string sessionId, out string map)
        => _maps.TryRemove(sessionId, out map!);
}
