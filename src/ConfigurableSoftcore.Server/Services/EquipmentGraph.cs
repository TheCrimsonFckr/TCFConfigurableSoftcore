using SPTarkov.Server.Core.Models.Eft.Common.Tables;

namespace ConfigurableSoftcore.Server.Services;

internal static class EquipmentGraph
{
    /// <summary>Item template id of the root "Equipment" container every equipped item hangs off.
    /// Used as a fallback only - BotBaseInventory.Equipment is the authoritative pointer.</summary>
    public const string EquipmentTemplateId = "55d7217a4bdc2d86028b456d";

    public static readonly HashSet<string> ContainerSlots =
        new(StringComparer.OrdinalIgnoreCase) { "Pockets", "TacticalVest", "Backpack" };

    /// <summary>Slots normal Tarkov never loses on death, independent of any restore mode.</summary>
    public static readonly HashSet<string> AlwaysKeptSlots =
        new(StringComparer.OrdinalIgnoreCase) { "SecuredContainer", "Scabbard" };

    /// <summary>Slots on a container-slot item that hold armour components rather than loot.</summary>
    public static readonly HashSet<string> ArmorComponentSlots =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Front_plate", "Back_plate", "Left_side_plate", "Right_side_plate",
            "Soft_armor_front", "Soft_armor_back", "Soft_armor_left", "Soft_armor_right",
            "Collar", "Shoulder_l", "Shoulder_r", "Groin", "Groin_back"
        };

    public static string? FindEquipmentRootId(BotBaseInventory? inventory)
    {
        if (inventory is null) return null;
        if (inventory.Equipment is { IsEmpty: false } equipment) return equipment.ToString();

        return inventory.Items?
            .FirstOrDefault(i => string.Equals(i.Template, EquipmentTemplateId, StringComparison.OrdinalIgnoreCase))
            ?.Id.ToString();
    }

    public static Dictionary<string, List<Item>> BuildChildrenByParent(List<Item> items)
    {
        var map = new Dictionary<string, List<Item>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            string itemId = item.Id;
            if (string.IsNullOrEmpty(item.ParentId) || string.IsNullOrEmpty(itemId)) continue;
            if (!map.TryGetValue(item.ParentId, out var children))
            {
                children = new List<Item>();
                map[item.ParentId] = children;
            }
            children.Add(item);
        }
        return map;
    }

    public static Dictionary<string, Item> IndexById(List<Item> items)
    {
        var map = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            string itemId = item.Id;
            if (!string.IsNullOrEmpty(itemId))
                map[itemId] = item;
        }
        return map;
    }

    public static HashSet<string> CollectSubtreeIds(string rootId, Dictionary<string, List<Item>> childrenByParent)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rootId };
        var queue = new Queue<string>();
        queue.Enqueue(rootId);

        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            if (!childrenByParent.TryGetValue(currentId, out var children)) continue;

            foreach (var child in children)
            {
                string childId = child.Id;
                if (!string.IsNullOrEmpty(childId) && ids.Add(childId))
                    queue.Enqueue(childId);
            }
        }

        return ids;
    }
}
