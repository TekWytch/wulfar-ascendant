using System;
using System.Collections.Generic;
using HarmonyLib;
using SandSailorStudio.Inventory;
using SSSGame;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Deeper kennel trough slots.
///
/// The trough is an <see cref="ItemContainer"/> with capacity 10 whose container type is
/// Storage_SmallItems_DogFood (sharedassets0, referenced by exactly two ItemContainerComponents - the
/// kennel food containers - and nothing else). That type sets overrideStackSizes = 1 and gives its
/// SmallItem storage class a stackSize of 1, which is why ten slots hold exactly ten food items and
/// empty in minutes with a full pack.
///
/// Read from the shipped bundle 2026-12-26:
///   Storage_SmallItems_DogFood     overrideStackSizes=1  SmallItem stackSize=1   (2 users - kennels)
///   Storage_SmallItems_FoodTrough  overrideStackSizes=0  SmallItem/SmallItem2=10 (13 users - field troughs)
/// so the target list matches by container-type NAME: the kennel is deepened, the field troughs are not,
/// and the change is a config edit away from being off.
///
/// Capacity is deliberately untouched. Ten slots stay ten slots - the UI grid and the interaction layout
/// are unchanged - and only the per-slot depth moves, so the trough holds capacity x stackSize food
/// items instead of capacity x 1.
///
/// 0.6.11: reverted to vanilla by default (KennelFoodFullStacks false, KennelFoodStackSize 1). 0.6.9/0.6.10
/// shipped deepened trough slots and were wrong in a way that mattered: a server not running this mod treats
/// raw red meat as UNCOUNTABLE and rejects every deepened stack ("Remote tried to change the count of ... that
/// is uncountable"), so the client showed a full trough while the server credited one item per slot - dogs
/// starved in front of visually full food. Dogs also feed from nearby containers and unskinned carcasses, so
/// the deepened trough was never load-bearing. Leave this off unless the server runs the same build and
/// `grep -ac uncountable` on its log reads 0.
///
/// 0.6.10 machinery, kept for that server-side case: "one full stack per slot" (KennelFoodFullStacks). Instead of a hardcoded depth
/// the slot takes the item's OWN stackSize (ItemInfo.stackSize - 10 for red meat), so a trough slot
/// holds as much of a food as a backpack slot would. KennelFoodStackSize stays as the fallback for the
/// ItemStorageClass overload, which is never handed an item to look at. Confirmed against the interop
/// assembly: ItemInfo.stackSize is a public int, and ItemContainerType has GetStackSize(ItemInfo) and
/// GetStackSize(ItemStorageClass).
/// </summary>
internal static class KennelFood
{
    private static readonly Dictionary<string, bool> MatchCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Logged = new(StringComparer.OrdinalIgnoreCase);

    internal static int Want
    {
        get
        {
            try { return Cfg.KennelFoodStackSize != null ? Cfg.KennelFoodStackSize.Value : 0; }
            catch { return 0; }
        }
    }

    internal static bool FullStacks
    {
        get
        {
            try { return Cfg.KennelFoodFullStacks != null && Cfg.KennelFoodFullStacks.Value; }
            catch { return false; }
        }
    }

    internal static bool IsTarget(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        bool hit;
        if (MatchCache.TryGetValue(name, out hit)) return hit;

        hit = false;
        try
        {
            string cfg = Cfg.KennelFoodTypes != null ? Cfg.KennelFoodTypes.Value : "";
            foreach (string raw in cfg.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.Equals(name.Trim(), raw.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    hit = true;
                    break;
                }
            }
        }
        catch { }

        MatchCache[name] = hit;
        if (hit && Logged.Add("seen:" + name))
            Plugin.L.LogInfo($"[food] kennel trough container type matched: '{name}'");
        return hit;
    }

    /// <summary>
    /// Raise the slot stack depth for the matched container types. Never lowers: a type that already
    /// stacks deeper than the depth we want keeps its own number, so this can only ever deepen.
    ///
    /// With <paramref name="item"/> supplied and full-stack mode on, the depth is that item's own
    /// stackSize - one full stack per slot, whatever the food. Without an item (the ItemStorageClass
    /// overload) the configured KennelFoodStackSize is used instead.
    /// </summary>
    internal static void Raise(ItemContainerType type, ItemInfo item, ref int result)
    {
        if (type == null) return;

        string name = null;
        try { name = type.name; } catch { }
        if (!IsTarget(name)) return;

        int depth = Want;
        bool perItem = false;
        if (FullStacks && item != null)
        {
            int own = 0;
            try { own = item.stackSize; } catch { }
            if (own > 0) { depth = own; perItem = true; }
        }
        if (depth <= 1 || result >= depth) return;

        int was = result;
        result = depth;
        if (Logged.Add("raise:" + name + ":" + depth))
            Plugin.L.LogInfo($"[food] trough '{name}': slot stack size {was} -> {depth}" +
                             (perItem ? " (that item's own stack size - one full stack per slot)" : "") +
                             ". Capacity is untouched - the kennel keeps its slots.");
    }

    /// <summary>
    /// One-line proof per kennel that the trough we mean is the trough we patched: container type name,
    /// real capacity, and the depth the game will now read. Called from the breeding scan; harmless if
    /// breeding is off because the audit path calls it too.
    /// </summary>
    internal static void Note(Kennel k)
    {
        if (k == null) return;
        int id;
        try { id = k.GetInstanceID(); } catch { return; }
        if (!Logged.Add("kennel:" + id)) return;

        try
        {
            ItemContainerComponent fc = null;
            try { fc = k.foodContainerComponent; } catch { }
            if (fc == null)
            {
                Plugin.L.LogWarning("[food] kennel has no foodContainerComponent - nothing to deepen on this one");
                return;
            }

            ItemContainer c = null;
            try { c = fc.container; } catch { }
            if (c == null)
            {
                Plugin.L.LogWarning("[food] kennel food container is null - cannot read its slots");
                return;
            }

            string tname = "<none>";
            try { if (c.containerType != null) tname = c.containerType.name; } catch { }
            int cap = 0;
            try { cap = c.capacity; } catch { }
            int want = Math.Max(Want, 1);
            bool targeted = IsTarget(tname);
            string mode = targeted
                ? (FullStacks ? "full stacks (per item)" : $"fixed {want}/slot")
                : "vanilla";
            string total = !targeted
                ? cap.ToString()
                : (FullStacks ? "capacity x the item's own stackSize" : (cap * want).ToString());

            Plugin.L.LogInfo($"[food] kennel trough: container type '{tname}', capacity {cap}, " +
                             $"targeted={targeted}, mode={mode}, fallback depth {want} -> " +
                             $"{total} food items when full (vanilla: {cap})");
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"[food] trough read failed ({e.GetType().Name}: {e.Message})");
        }
    }
}

// Both overloads are patched: the class lookup is what the storage code uses when the container type
// overrides stack sizes, and the ItemInfo overload is the path taken when it does not - patching both
// means the answer is our number whichever route the call arrives on.
[HarmonyPatch(typeof(ItemContainerType), "GetStackSize", new[] { typeof(ItemStorageClass) })]
internal static class TroughStackByClass
{
    private static void Postfix(ItemContainerType __instance, ref int __result)
    {
        KennelFood.Raise(__instance, null, ref __result);
    }
}

[HarmonyPatch(typeof(ItemContainerType), "GetStackSize", new[] { typeof(ItemInfo) })]
internal static class TroughStackByItem
{
    private static void Postfix(ItemContainerType __instance, ItemInfo itemInfo, ref int __result)
    {
        KennelFood.Raise(__instance, itemInfo, ref __result);
    }
}
