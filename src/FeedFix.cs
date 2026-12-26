using System;
using System.Collections.Generic;
using HarmonyLib;
using SSSGame;
using SSSGame.AI.FSM;

namespace Aelith.WulfarAscendant;

/// <summary>
/// The actual fix.
///
/// ASKA ships seven different "Find Pet Food" behaviours. They have drifted badly apart
/// (values read straight out of the FSM assets, SSSGame_AI_FSM_FSM_PetFindFood.json):
///
///   FSM                    world  hungry  storage  depth  matureOnly  premiseOnly  outsideIfSuffering
///   DogIdleQuest            80     120     -1/-1     100       1           0               1
///   DogPartyFollowQuest     16      15     16/15     100       0           0               0  &lt;- hungry range SMALLER
///   PupIdleQuest            15      15     15/15       0       1           1               0
///   KycklingChickQuest      15      15     15/15       0       0           0               0
///   KycklingIdleQuest       15      15     15/15       0       1           1               0
///   SmolkrIdleQuest         15      15     15/15       0       1           1               0
///   SmolkrKittenQuest       15      15     15/15       0       0           0               0
///
/// A dog parked at the kennel runs DogIdleQuest: 80m, 120m while hungry, will leave the kennel
/// when suffering. The moment it follows the party it runs DogPartyFollowQuest: a 15m search that
/// is a metre SHORTER when hungry, and that never leaves the kennel search space. With depth 0 on
/// five of the seven variants, food sitting one container down is not even a candidate.
///
/// That is the "starves next to a full feeder" report: not hunger going wrong, but the search
/// being narrower than the dog's eyeballs.
///
/// vStateAction is a ScriptableObject shared by every pet of that variant, so this normalises the
/// behaviour once per variant rather than per pet. We never touch _OnHungerChanged - that is the
/// other mod's method, and colliding there would silently disable one of us. We do not suppress
/// starvation either; we only make sure the search a hungry pet performs can reach the food.
/// </summary>
[HarmonyPatch(typeof(FSM_PetFindFood), "OnStateEnter")]
internal static class FeedFix
{
    private static int _entries;
    private static readonly HashSet<string> Reported = new();

    [HarmonyPrefix]
    private static void Prefix(FSM_PetFindFood __instance)
    {
        if (__instance is null) return;
        try
        {
            _entries++;
            string variant = VariantName(__instance);
            bool firstOfVariant = Reported.Add(variant);
            bool verbose = Cfg.LogEverySearch.Value || firstOfVariant ||
                           _entries <= Cfg.VerboseInterventions.Value;

            var notes = verbose ? new List<string>(4) : null;
            if (Cfg.FixEnabled.Value) Apply(__instance, notes);

            if (notes is { Count: > 0 })
                Plugin.L.LogInfo($"[feed] {variant}: {string.Join(", ", notes)}");
            else if (Cfg.LogEverySearch.Value)
                Plugin.L.LogInfo($"[feed] {variant}: no change needed " +
                                 $"(world {__instance.worldSearchRange:0.#}/{__instance.worldSearchRangeHungry:0.#}, " +
                                 $"storage {__instance.storageSearchRange:0.#}/{__instance.storageSearchRangeHungry:0.#}, " +
                                 $"depth {__instance.maxDecompositionDepth}, " +
                                 $"premiseOnly={__instance.onlySearchInsideKennelPremise}, " +
                                 $"outsideIfSuffering={__instance.searchOutsideKennelsIfSuffering})");
        }
        catch (Exception e)
        {
            // Never let a prefix throw into the FSM - that would break pet AI outright.
            Plugin.L.LogWarning($"[feed] prefix failed: {e.GetType().Name}: {e.Message}");
        }
    }

    private static void Apply(FSM_PetFindFood a, List<string> notes)
    {
        // Never shrink a value, and never overwrite vanilla's -1 sentinel ("unlimited").
        Widen(() => a.worldSearchRange, v => a.worldSearchRange = v,
              Cfg.WorldRange.Value, "worldRange", notes);
        Widen(() => a.worldSearchRangeHungry, v => a.worldSearchRangeHungry = v,
              Cfg.WorldRange.Value, "worldRangeHungry", notes);
        Widen(() => a.storageSearchRange, v => a.storageSearchRange = v,
              Cfg.StorageRange.Value, "storageRange", notes);
        Widen(() => a.storageSearchRangeHungry, v => a.storageSearchRangeHungry = v,
              Cfg.StorageRange.Value, "storageRangeHungry", notes);

        // Depth 0 means "top level only" - food inside a feeder or chest is invisible to those pets.
        if (a.maxDecompositionDepth < Cfg.DecompositionDepth.Value)
        {
            notes?.Add($"depth {a.maxDecompositionDepth}->{Cfg.DecompositionDepth.Value}");
            a.maxDecompositionDepth = Cfg.DecompositionDepth.Value;
        }

        if (Cfg.ForceSearchSources.Value)
        {
            if (!a.searchWorld) { a.searchWorld = true; notes?.Add("searchWorld on"); }
            if (!a.searchStorages) { a.searchStorages = true; notes?.Add("searchStorages on"); }
        }

        if (Cfg.RelaxKennelRestrictions.Value)
        {
            // The kennel premise is the single worst offender: three variants refuse to look
            // outside it at all, and six refuse to leave it even while suffering.
            if (a.onlySearchInsideKennelPremise)
            {
                a.onlySearchInsideKennelPremise = false;
                notes?.Add("premiseOnly off");
            }

            if (!a.searchOutsideKennelsIfSuffering)
            {
                a.searchOutsideKennelsIfSuffering = true;
                notes?.Add("outsideIfSuffering on");
            }

            // Mature pets are pinned to the host kennel; the idle dog variant is the only one
            // that also refuses to give that up while suffering.
            if (a.onlySearchInHostKennelWhenMature)
            {
                a.onlySearchInHostKennelWhenMature = false;
                notes?.Add("hostKennelOnly off");
            }
        }
    }

    private static void Widen(Func<float> get, Action<float> set, float target,
                              string label, List<string> notes)
    {
        if (target < 0f) return;   // config says leave the asset value alone for this field
        float current = get();
        if (current < 0f) return;  // asset sentinel (unlimited / disabled) - honour it
        if (current >= target) return;
        notes?.Add($"{label} {current:0.#}->{target:0.#}");
        set(target);
    }

    private static string VariantName(FSM_PetFindFood a)
    {
        try
        {
            string n = a.parentFSM != null ? a.parentFSM.name : null;
            if (!string.IsNullOrEmpty(n)) return n.Replace("FSM_", string.Empty);
        }
        catch { }
        return "FSM_PetFindFood";
    }
}
