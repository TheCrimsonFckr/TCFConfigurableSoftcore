using SPTarkov.Common.Models.Logging;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Utils.Cloners;
using ConfigurableSoftcore.Server.Config;

namespace ConfigurableSoftcore.Server.Services;

/// <summary>
/// Raid-end death handling, called from the Harmony patches on SPT's InRaidHelper and
/// LocationLifecycleService. On death, restores whichever equipped items the configured
/// <see cref="RestoreMode"/> says should survive, then lets normal death processing remove
/// everything that wasn't protected.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class SoftcoreDeathService(
    ISptLogger<SoftcoreDeathService> logger,
    ICloner cloner,
    SoftcoreConfigService config,
    RestoreState restoreState,
    RaidMapState raidMapState,
    MailSendService mailSendService)
{
    [ThreadStatic]
    private static bool _preserveFoundInRaidForThisCall;

    public bool PreserveFoundInRaidForThisCall => _preserveFoundInRaidForThisCall;

    public void BeforeHandlePostRaidPmc(MongoId sessionId, PmcData? serverProfile, bool isSurvived,
        bool isTransfer, EndLocalRaidRequestData request, string? locationName)
    {
        if (string.IsNullOrEmpty(locationName))
        {
            if (config.Current.Debug)
                logger.Debug($"[ConfigurableSoftcore] {sessionId}: SPT passed no map name for this raid.");
            return;
        }

        var map = locationName.ToLowerInvariant();
        raidMapState.SetMap(sessionId.ToString(), map);

        if (config.Current.Debug)
            logger.Debug($"[ConfigurableSoftcore] {sessionId}: captured map '{map}'.");

        PreFilterLostInsuredItems(sessionId, serverProfile, isSurvived, isTransfer, request, map);
    }

    public void BeforeSetInventory(MongoId sessionId, PmcData serverProfile,
        PmcData postRaidProfile, bool isSurvived, bool isTransfer)
    {
        _preserveFoundInRaidForThisCall = false;

        var cfg = config.Current;
        raidMapState.TryConsumeMap(sessionId.ToString(), out var map);
        var mode = config.ResolveMode(sessionId.ToString(), string.IsNullOrEmpty(map) ? null : map);
        var restoring = cfg.Enabled && !isSurvived && !isTransfer && mode != RestoreMode.Vanilla;

        if (!restoring) return;

        _preserveFoundInRaidForThisCall = cfg.PreserveFoundInRaid;

        var protectedIds = ApplyMode(mode, serverProfile, postRaidProfile);
        restoreState.MarkProtected(sessionId.ToString(), protectedIds);

        if (cfg.StripInsuranceForKeptItems)
        {
            try
            {
                var unInsured = StripInsuranceForProtectedItems(serverProfile, protectedIds);
                if (cfg.Debug && unInsured > 0)
                {
                    logger.Debug(
                        $"[ConfigurableSoftcore] {sessionId}: removed {unInsured} kept item(s) from " +
                        $"InsuredItems to prevent an insurance-return duplicate.");
                }
            }
            catch (Exception ex)
            {
                logger.Error(
                    $"[ConfigurableSoftcore] {sessionId}: StripInsuranceForKeptItems failed, continuing " +
                    $"without it - kept items may also be returned via insurance this raid. {ex}");
            }
        }

        logger.Info(
            $"[ConfigurableSoftcore] {sessionId} died on {(map ?? "unknown map")}: mode={mode}, " +
            $"kept {protectedIds.Count} item(s).");

        if (cfg.Debug)
        {
            logger.Debug(
                $"[ConfigurableSoftcore] {sessionId}: preserveFoundInRaid={_preserveFoundInRaidForThisCall}, " +
                $"notifyPlayer={cfg.NotifyPlayer}.");
        }

        if (cfg.NotifyPlayer)
        {
            mailSendService.SendSystemMessageToPlayer(sessionId, BuildNotificationText(mode, protectedIds.Count), null);
        }
    }

    public void AfterSetInventory() => _preserveFoundInRaidForThisCall = false;

    /// <summary>Returns true when this mod handled the deletion and SPT's own DeleteInventory
    /// must not run.</summary>
    public bool TryDeleteInventory(PmcData pmcData, MongoId sessionId)
    {
        if (restoreState.TryConsumeProtected(sessionId.ToString(), out var protectedIds))
        {
            var removed = DeleteUnprotected(pmcData, protectedIds);

            logger.Info(
                $"[ConfigurableSoftcore] {sessionId}: DeleteInventory spared {protectedIds.Count} protected " +
                $"item(s), removed {removed}.");

            return true;
        }

        logger.Warning(
            $"[ConfigurableSoftcore] {sessionId}: DeleteInventory found no protected items for this session - " +
            $"falling through to SPT's normal death processing, all equipment will be lost.");

        return false;
    }

    private static string BuildNotificationText(RestoreMode mode, int keptCount) => mode switch
    {
        RestoreMode.KeepEverything =>
            $"Configurable Softcore: you died, but everything was restored ({keptCount} item(s)).",
        RestoreMode.KeepGearOnly =>
            $"Configurable Softcore: you died. Your gear was kept, but pocket/rig/backpack contents " +
            $"were lost ({keptCount} item(s) kept).",
        RestoreMode.KeepEntryItems =>
            $"Configurable Softcore: you died. Your gear and starting items were kept; anything picked " +
            $"up during the raid was lost ({keptCount} item(s) kept).",
        _ => $"Configurable Softcore: {keptCount} item(s) kept."
    };

    /// <summary>
    /// Predicts which items <see cref="BeforeSetInventory"/> is about to protect (same ApplyMode
    /// logic, read-only - see PredictProtectedIds) and removes them from request.LostInsuredItems
    /// before SPT's InsuranceService sees them. Without this, InsuranceService still gets asked to
    /// process those items, can't find them in InsuredItems (BeforeSetInventory already stripped
    /// that entry), and logs a noisy [Error] "unable to find insurance details" per item even
    /// though nothing is actually wrong. BeforeSetInventory's own InsuredItems strip stays in
    /// place as a fallback in case this prediction ever disagrees with what it actually protects.
    /// </summary>
    private void PreFilterLostInsuredItems(MongoId sessionId, PmcData? serverProfile, bool isSurvived,
        bool isTransfer, EndLocalRaidRequestData request, string map)
    {
        try
        {
            var cfg = config.Current;
            if (!cfg.Enabled || !cfg.StripInsuranceForKeptItems) return;
            if (request.LostInsuredItems is null || !request.LostInsuredItems.Any()) return;
            if (isSurvived || isTransfer) return;

            var mode = config.ResolveMode(sessionId.ToString(), map);
            if (mode == RestoreMode.Vanilla) return;

            var postRaidProfile = request.Results?.Profile;
            if (serverProfile is null || postRaidProfile is null) return;

            var predictedIds = PredictProtectedIds(mode, serverProfile, postRaidProfile);
            if (predictedIds.Count == 0) return;

            var before = request.LostInsuredItems.Count();
            request.LostInsuredItems = request.LostInsuredItems
                .Where(i =>
                {
                    var id = i.Id.ToString();
                    return string.IsNullOrEmpty(id) || !predictedIds.Contains(id);
                })
                .ToList();
            var removed = before - request.LostInsuredItems.Count();

            if (cfg.Debug && removed > 0)
            {
                logger.Debug(
                    $"[ConfigurableSoftcore] {sessionId}: pre-filtered {removed} item(s) out of " +
                    $"LostInsuredItems ahead of insurance processing (predicted mode={mode} keep-list).");
            }
        }
        catch (Exception ex)
        {
            logger.Error(
                $"[ConfigurableSoftcore] {sessionId}: PreFilterLostInsuredItems failed, continuing without it - " +
                $"kept items may log a noisy (but harmless) insurance lookup error this raid. {ex}");
        }
    }

    private static int StripInsuranceForProtectedItems(PmcData serverProfile, HashSet<string> protectedIds)
    {
        var insured = serverProfile.InsuredItems;
        if (insured is null || insured.Count == 0 || protectedIds.Count == 0) return 0;

        return insured.RemoveAll(i =>
        {
            var id = i.ItemId?.ToString();
            return !string.IsNullOrEmpty(id) && protectedIds.Contains(id);
        });
    }

    private HashSet<string> ApplyMode(RestoreMode mode, PmcData serverProfile, PmcData postRaidProfile)
    {
        var protectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var entryItems = serverProfile.Inventory?.Items;
        var exitItems = postRaidProfile.Inventory?.Items;
        if (entryItems is null || exitItems is null) return protectedIds;

        var equipmentRootId = EquipmentGraph.FindEquipmentRootId(serverProfile.Inventory);
        if (equipmentRootId is null) return protectedIds;

        var entryChildren = EquipmentGraph.BuildChildrenByParent(entryItems);
        var entryById = EquipmentGraph.IndexById(entryItems);

        // SecuredContainer/Scabbard contents are never lost on death in vanilla Tarkov - the
        // client already reports them intact in postRaidProfile, so just protect whatever's
        // already there. Restoring them from the entry snapshot instead would wipe out anything
        // stashed in the secure container during the raid, which is the opposite of "always kept".
        ProtectAlwaysKeptSlots(equipmentRootId, exitItems, protectedIds);

        if (mode == RestoreMode.KeepEverything)
        {
            var subtreeIds = EquipmentGraph.CollectSubtreeIds(equipmentRootId, entryChildren);
            RestoreSubtree(subtreeIds, entryById, exitItems, protectedIds);

            // "Nothing is lost" also covers items picked up during the raid, which only exist
            // in the post-raid (exit) list - re-walk it after the restore above and protect
            // everything still under the equipment tree, not just the entry-side ids.
            var exitChildren = EquipmentGraph.BuildChildrenByParent(exitItems);
            foreach (var id in EquipmentGraph.CollectSubtreeIds(equipmentRootId, exitChildren))
                protectedIds.Add(id);

            return protectedIds;
        }

        if (!entryChildren.TryGetValue(equipmentRootId, out var slotItems)) return protectedIds;

        foreach (var slotItem in slotItems)
        {
            string slotItemId = slotItem.Id;
            if (string.IsNullOrEmpty(slotItemId)) continue;
            if (!string.IsNullOrEmpty(slotItem.SlotId) && EquipmentGraph.AlwaysKeptSlots.Contains(slotItem.SlotId))
                continue; // already handled above

            var isContainer = !string.IsNullOrEmpty(slotItem.SlotId) && EquipmentGraph.ContainerSlots.Contains(slotItem.SlotId);

            if (!isContainer || mode == RestoreMode.KeepEntryItems)
            {
                var subtreeIds = EquipmentGraph.CollectSubtreeIds(slotItemId, entryChildren);
                RestoreSubtree(subtreeIds, entryById, exitItems, protectedIds);
            }
            else
            {
                // KeepGearOnly + container slot: keep the container itself and any armour
                // fitted to it, leave its stored contents to normal death processing.
                protectedIds.Add(slotItemId);
                RestoreArmorComponents(slotItemId, entryChildren, entryById, exitItems, protectedIds);
            }
        }

        return protectedIds;
    }

    /// <summary>
    /// Read-only mirror of <see cref="ApplyMode"/>'s id-selection logic, used by
    /// <see cref="PreFilterLostInsuredItems"/> to know which items will be protected before
    /// SetInventory actually runs - so it can strip them out of the raid-end request's
    /// LostInsuredItems before SPT's InsuranceService ever tries to look them up. Unlike
    /// ApplyMode, this never mutates postRaidProfile/exitItems.
    /// </summary>
    internal static HashSet<string> PredictProtectedIds(RestoreMode mode, PmcData serverProfile, PmcData postRaidProfile)
    {
        var protectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var entryItems = serverProfile.Inventory?.Items;
        var exitItems = postRaidProfile.Inventory?.Items;
        if (entryItems is null || exitItems is null) return protectedIds;

        var equipmentRootId = EquipmentGraph.FindEquipmentRootId(serverProfile.Inventory);
        if (equipmentRootId is null) return protectedIds;

        var entryChildren = EquipmentGraph.BuildChildrenByParent(entryItems);

        ProtectAlwaysKeptSlots(equipmentRootId, exitItems, protectedIds);

        if (mode == RestoreMode.KeepEverything)
        {
            foreach (var id in EquipmentGraph.CollectSubtreeIds(equipmentRootId, entryChildren))
                protectedIds.Add(id);

            var exitChildren = EquipmentGraph.BuildChildrenByParent(exitItems);
            foreach (var id in EquipmentGraph.CollectSubtreeIds(equipmentRootId, exitChildren))
                protectedIds.Add(id);

            return protectedIds;
        }

        if (!entryChildren.TryGetValue(equipmentRootId, out var slotItems)) return protectedIds;

        foreach (var slotItem in slotItems)
        {
            string slotItemId = slotItem.Id;
            if (string.IsNullOrEmpty(slotItemId)) continue;
            if (!string.IsNullOrEmpty(slotItem.SlotId) && EquipmentGraph.AlwaysKeptSlots.Contains(slotItem.SlotId))
                continue;

            var isContainer = !string.IsNullOrEmpty(slotItem.SlotId) && EquipmentGraph.ContainerSlots.Contains(slotItem.SlotId);

            if (!isContainer || mode == RestoreMode.KeepEntryItems)
            {
                foreach (var id in EquipmentGraph.CollectSubtreeIds(slotItemId, entryChildren))
                    protectedIds.Add(id);
            }
            else
            {
                protectedIds.Add(slotItemId);
                CollectArmorComponentIds(slotItemId, entryChildren, protectedIds);
            }
        }

        return protectedIds;
    }

    private static void ProtectAlwaysKeptSlots(string equipmentRootId, List<Item> exitItems, HashSet<string> protectedIds)
    {
        var exitChildren = EquipmentGraph.BuildChildrenByParent(exitItems);
        if (!exitChildren.TryGetValue(equipmentRootId, out var slotItems)) return;

        foreach (var slotItem in slotItems)
        {
            string slotItemId = slotItem.Id;
            if (string.IsNullOrEmpty(slotItemId) || string.IsNullOrEmpty(slotItem.SlotId)) continue;
            if (!EquipmentGraph.AlwaysKeptSlots.Contains(slotItem.SlotId)) continue;

            foreach (var id in EquipmentGraph.CollectSubtreeIds(slotItemId, exitChildren))
                protectedIds.Add(id);
        }
    }

    /// <summary>Restores the armour fitted into a container-slot item's own armour slots
    /// (plates, soft inserts, collar, shoulders) without touching its stored contents.</summary>
    private void RestoreArmorComponents(string containerId, Dictionary<string, List<Item>> entryChildren,
        Dictionary<string, Item> entryById, List<Item> exitItems, HashSet<string> protectedIds)
    {
        if (!entryChildren.TryGetValue(containerId, out var children)) return;

        foreach (var child in children)
        {
            string childId = child.Id;
            if (string.IsNullOrEmpty(childId) || string.IsNullOrEmpty(child.SlotId)) continue;
            if (!EquipmentGraph.ArmorComponentSlots.Contains(child.SlotId)) continue;

            RestoreSubtree(EquipmentGraph.CollectSubtreeIds(childId, entryChildren),
                entryById, exitItems, protectedIds);
        }
    }

    /// <summary>Read-only mirror of <see cref="RestoreArmorComponents"/> for
    /// <see cref="PredictProtectedIds"/>.</summary>
    private static void CollectArmorComponentIds(string containerId,
        Dictionary<string, List<Item>> entryChildren, HashSet<string> protectedIds)
    {
        if (!entryChildren.TryGetValue(containerId, out var children)) return;

        foreach (var child in children)
        {
            string childId = child.Id;
            if (string.IsNullOrEmpty(childId) || string.IsNullOrEmpty(child.SlotId)) continue;
            if (!EquipmentGraph.ArmorComponentSlots.Contains(child.SlotId)) continue;

            foreach (var id in EquipmentGraph.CollectSubtreeIds(childId, entryChildren))
                protectedIds.Add(id);
        }
    }

    private void RestoreSubtree(HashSet<string> subtreeIds, Dictionary<string, Item> entryById,
        List<Item> exitItems, HashSet<string> protectedIds)
    {
        exitItems.RemoveAll(i => subtreeIds.Contains(i.Id.ToString()));

        foreach (var id in subtreeIds)
        {
            if (entryById.TryGetValue(id, out var entryItem))
                exitItems.Add(cloner.Clone(entryItem)!);
        }

        foreach (var id in subtreeIds)
            protectedIds.Add(id);
    }

    private int DeleteUnprotected(PmcData pmcData, HashSet<string> protectedIds)
    {
        var items = pmcData.Inventory?.Items;
        if (items is null)
        {
            logger.Warning(
                "[ConfigurableSoftcore] DeleteInventory: profile inventory items were null, nothing removed.");
            return 0;
        }

        var equipmentRootId = EquipmentGraph.FindEquipmentRootId(pmcData.Inventory);
        if (equipmentRootId is null)
        {
            logger.Warning(
                "[ConfigurableSoftcore] DeleteInventory: no equipment root found on the profile, nothing removed.");
            return 0;
        }

        var childrenByParent = EquipmentGraph.BuildChildrenByParent(items);
        var allEquippedIds = EquipmentGraph.CollectSubtreeIds(equipmentRootId, childrenByParent);
        allEquippedIds.Remove(equipmentRootId);

        var toRemove = new HashSet<string>(
            allEquippedIds.Where(id => !protectedIds.Contains(id)),
            StringComparer.OrdinalIgnoreCase);

        if (config.Current.Debug)
        {
            logger.Debug(
                $"[ConfigurableSoftcore] DeleteInventory: equipmentRoot={equipmentRootId}, " +
                $"{allEquippedIds.Count} equipped item(s) on profile, {protectedIds.Count} protected, " +
                $"{toRemove.Count} unprotected.");
        }

        if (toRemove.Count == 0) return 0;

        return items.RemoveAll(i => toRemove.Contains(i.Id.ToString()));
    }
}
