using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HarmonyLib;
using Il2CppInterop.Runtime;
using SandSailorStudio.Inventory;
using SSSGame;
using UnityEngine;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Pillar 3: procreation, Valheim-style.
///
/// Why this model and not "male + female": SSSGame.Pet carries NO sex field, and PetDataSheet carries
/// none either. Sex exists only on the dog-box *item* (Kennel.IsFemale(Item)), so the sex of a dog that
/// is actually walking around cannot be read at all. Valheim's rule - no sex, two adults in range
/// procreate - is therefore not just the preferred design, it is the only one the shipped data can
/// express. DomesticSmolkr is the SMILK animal and shares nothing with dogs, so there is no vanilla
/// breeding code to hook either; this loop is written from scratch against the kennel's own APIs.
///
/// The trick that makes a pup possible at all: a dog box IS the game's native "unspawned dog". So the
/// pup is minted as an Item, flagged immature, and only THEN handed to the kennel, whose _AddDogBox
/// handler reads the flag at add time and spawns/saves it down its normal path. No custom save format,
/// no hand-built AnimalDeserializeData (which is a protected struct needing a raw DataObject anyway).
///
/// GUARD-PACK MODEL - rewritten 2026-12-25 17:35 after the first pup matured and proved the old gate
/// unsatisfiable. A grown dog can never be put back in the pen: on maturity the kennel releases it
/// (releasePetsWhenFullyGrown), it guards that kennel, and from then on it only roams the kennel's
/// permitted area. So a gate that asks "are two dogs inside the pen" can never pass twice, and a gate
/// that measures metres from the kennel transform was measuring the wrong field - kennel.
/// premiseMaxDistance reads 1 on a real kennel because it is an allowance on the premise COLLIDER,
/// not a radius. The gate therefore works like this:
///
///   1. Membership comes from OWNERSHIP, never from location (a dog belongs here because it was hosted
///      here, still names this kennel, or reports a host position that is this kennel).
///   2. The breeding area is the kennel's premise collider, flattened on Y, because that collider is
///      exactly the region its released dogs are allowed to roam in.
///   3. Two grown dogs must be inside that area AND within pair radius of EACH OTHER. Pet-to-pet is the
///      Valheim rule; kennel-to-pet was only ever a proxy for it and breaks the moment dogs roam.
///
/// Assignment gate: four tiers, strongest first:
///   1. registry of UniquePetId -> kennel, seeded from Kennel.AddHostedPet and from any live host link,
///   2. TryGetHostKennel(), which only answers while the dog is actually housed,
///   3. the durable networked KennelId, compared against an id learned FROM a pet that named this
///      kennel (the kennel's own NetworkId is not reachable - Structure.Ids holds no such field),
///   4. last resort for a plain reload: TryGetHostPosition, the position of the thing the dog guards.
///      A released dog keeps that even when 1-3 are cold, and it is the only signal available in a
///      session that loaded a save instead of watching the dog get hosted.
/// </summary>
public class BreedingDriver : MonoBehaviour
{
    public BreedingDriver(IntPtr ptr) : base(ptr) { }

    // Cooldown must survive a reload, or quitting and coming back hands you a free litter. Expiry is
    // stored as UTC ticks against the kennel's networked id, which is stable across sessions; the
    // instance id is kept alongside as a same-session alias only, because a reload renumbers it.
    private static readonly Dictionary<string, long> _coolUntilUtc = new();
    private static bool _coolLoaded;
    private static string _coolFile;
    private static readonly Dictionary<int, string> _kennelNetId = new();
    private static readonly Dictionary<int, int> _petOfKennel = new();
    private static readonly Dictionary<int, ItemInfo> _boxInfo = new();
    private static readonly Dictionary<int, string> _lastReason = new();

    private static ItemInfo _dogBoxTemplate;

    private static bool _announcedOn;

    private float _nextTick;

    private void Update()
    {
        if (!Cfg.BreedEnabled.Value)
        {
            if (_announcedOn) { _announcedOn = false; Plugin.L.LogInfo("[breed] disabled by config."); }
            return;
        }
        if (!_announcedOn)
        {
            _announcedOn = true;
            Plugin.L.LogInfo($"[breed] armed: every {Cfg.BreedInterval.Value:0}s, cap {Cfg.BreedCap.Value} dogs, " +
                             $"cooldown {Cfg.BreedCooldown.Value:0} min, food " +
                             $"{(Cfg.BreedRequireFood.Value ? $"required (>={Cfg.BreedMinFood.Value})" : "not required")}, " +
                             $"gate: two grown dogs of this kennel inside its premise and within {PairRadius():0}m of each other, " +
                             $"settlement allowance {Cfg.BreedMilitiaRatio.Value:0.##} dog(s) per militia slot " +
                             (MilitiaSlots() > 0
                                 ? $"({MilitiaSlots()} slots -> {MilitiaDogCap()} dogs)"
                                 : "(militia slots not readable yet, floor applies)"));
        }

        float now = Time.unscaledTime;
        if (now < _nextTick) return;
        _nextTick = now + Mathf.Max(2f, Cfg.BreedInterval.Value);
        try { TickAll(now); }
        catch (Exception e) { Plugin.L.LogWarning($"[breed] tick failed ({e.GetType().Name}: {e.Message})"); }
    }

    // ---- learning, called from Harmony patches ------------------------------------------------

    internal static void RememberPetOfKennel(int uniquePetId, int kennelInstanceId)
    {
        if (uniquePetId > 0) _petOfKennel[uniquePetId] = kennelInstanceId;
    }

    internal static void RememberKennelNetId(int kennelInstanceId, string netId)
    {
        if (string.IsNullOrEmpty(netId) || netId == "0") return;
        bool first = !_kennelNetId.TryGetValue(kennelInstanceId, out var was) || was != netId;
        _kennelNetId[kennelInstanceId] = netId;
        if (!first) return;

        // A cooldown may have been started before this kennel's durable id was known. Carry it over
        // so the entry does not stay stranded under an instance id that dies with the session.
        string inst = InstKey(kennelInstanceId), net = "net:" + netId;
        if (_coolUntilUtc.TryGetValue(inst, out long exp))
        {
            _coolUntilUtc[net] = exp;
            SaveCooldown();
            Plugin.L.LogInfo($"[breed] cooldown keyed to kennel net id {netId} (carried from instance id)");
        }
    }

    internal static void RememberSpecies(int kennelInstanceId, ItemInfo info)
    {
        if (info != null) _boxInfo[kennelInstanceId] = info;
    }

    // ---- the loop -----------------------------------------------------------------------------

    private static void TickAll(float now)
    {
        var kennels = FindObjectsOfType<Kennel>();
        if (kennels == null || kennels.Length == 0) return;
        var pets = FindObjectsOfType<Pet>();
        if (pets == null || pets.Length == 0) return;

        // Global headcount for the militia-scaled allowance. Boxes waiting in a pen count too: a box IS a
        // dog that has not spawned yet, and leaving it out lets one litter overshoot the allowance.
        int globalDogs = pets.Length;
        foreach (var k in kennels) KennelFood.Note(k);
        foreach (var k in kennels)
        {
            if (k == null) continue;
            try { globalDogs += PenBoxCount(k); } catch { }
        }

        foreach (var k in kennels)
        {
            if (k == null) continue;
            try { Consider(k, pets, now, globalDogs); }
            catch (Exception e)
            {
                Plugin.L.LogWarning($"[breed] kennel {NameOf(k)}: {e.GetType().Name}: {e.Message}");
            }
        }
    }

    private static void Consider(Kennel k, Pet[] pets, float now, int globalDogs)
    {
        int key = k.GetInstanceID();
        LearnSpecies(k, key);

        Scan(k, key, pets, out int hosted, out var grown);

        if (hosted == 0) return;   // no dog belongs here; stay silent, not a breeding site

        if (OnCooldown(k, key, out float cdLeft))
        {
            Note(key, $"cooldown, {cdLeft:0}s left");
            return;
        }
        if (grown.Count < 2)
        {
            Note(key, $"needs 2 grown dogs of this kennel inside its premise ({AreaRadius(k):0}m): " +
                      $"has {grown.Count} grown in area, {hosted} hosted here");
            return;
        }

        float pair = ClosestPair(grown, out var a, out var b);
        float need = PairRadius();
        if (pair > need)
        {
            Note(key, $"{grown.Count} grown dogs belong here but the closest pair is {pair:0.#}m apart " +
                      $"(need <={need:0}m) - they roam the premise, so let them drift into the same corner");
            return;
        }

        int cap = Cfg.BreedCap.Value;
        int penBoxes = PenBoxCount(k);
        if (cap > 0 && hosted + penBoxes >= cap)
        {
            Note(key, penBoxes > 0
                ? $"pen full: {hosted} dog(s) + {penBoxes} box(es) waiting in the pen, cap {cap}"
                : $"pen full: {hosted} of {cap} dogs hosted here");
            return;
        }

        int allowance = MilitiaDogCap();
        if (allowance > 0 && globalDogs >= allowance)
        {
            Note(key, $"settlement dog allowance reached: {globalDogs} dog(s) alive or in a pen against " +
                      $"{allowance} ({MilitiaSlots()} militia slot(s) x {Cfg.BreedMilitiaRatio.Value:0.##}) - " +
                      "raise the Eye of Odin, or set Breeding/MilitiaDogRatio to 0 to lift this");
            return;
        }
        if (Cfg.BreedRequireFood.Value && FoodCount(k) < Cfg.BreedMinFood.Value)
        {
            Note(key, $"needs food: kennel feeder holds {FoodCount(k)}, want >={Cfg.BreedMinFood.Value}");
            return;
        }
        if (!_boxInfo.TryGetValue(key, out var info) || info == null)
        {
            Note(key, "no dog-box species known yet - put one dog box in this kennel's box slot once " +
                      "and the species is remembered for the session");
            return;
        }

        Spawn(k, key, info, a, b, pair, now);
    }

    // ---- settlement dog allowance ---------------------------------------------------------------

    // Militia slots are the game's own number: VillagerOutlet.militiaPopulation, granted by the Eye of
    // Odin tier (the Eye's SettlementTemplate carries militiaPopulationCount). Reading it live means the
    // allowance tracks whatever tier the save is actually on, with no table to keep in sync. Cached for
    // 10s because this runs on the breeding tick and the value only changes when the Eye is upgraded.
    private static int _militiaSlots;
    private static float _militiaNextRead;
    private static bool _militiaWarned;
    private static bool _militiaLogged;
    private static bool _noOutletWarned;

    private static int MilitiaSlots()
    {
        float now = Time.unscaledTime;
        if (now < _militiaNextRead) return _militiaSlots;
        _militiaNextRead = now + 10f;

        int best = 0;
        int found = 0;
        int owned = 0;
        try
        {
            // Resources.FindObjectsOfTypeAll, NOT Object.FindObjectsOfType<VillagerOutlet>(): IL2CPP only
            // emits the generic instantiations the game itself calls, and ASKA never calls
            // FindObjectsOfType<VillagerOutlet>(), so that overload silently returns nothing - 0.6.7
            // shipped exactly that and logged "militia slots not readable yet" for a whole session.
            // FindObjectsOfTypeAll<T> is an interop helper with no game-side instantiation to strip, but it
            // also returns prefab assets out of the bundle, so live outlets are the ones with an
            // OwnerStructure wired; if none carry one, use every hit rather than reporting zero.
            var outlets = Resources.FindObjectsOfTypeAll<VillagerOutlet>();
            var all = new List<int>();
            var live = new List<int>();
            if (outlets != null)
            {
                foreach (var o in outlets)
                {
                    if (o == null) continue;
                    int m;
                    try { m = o.GetMaxMilitiaCount(); }
                    catch
                    {
                        try
                        {
                            var pi = o.GetType().GetProperty("militiaPopulation");
                            if (pi != null) m = Convert.ToInt32(pi.GetValue(o));
                            else
                            {
                                var fi = o.GetType().GetField("militiaPopulation");
                                m = fi != null ? Convert.ToInt32(fi.GetValue(o)) : 0;
                            }
                        }
                        catch { continue; }
                    }
                    all.Add(m);
                    bool hasOwner = false;
                    try { hasOwner = o.OwnerStructure != null; } catch { }
                    if (hasOwner) live.Add(m);
                }
            }

            owned = live.Count;
            var pick = live.Count > 0 ? live : all;
            found = pick.Count;
            foreach (var m in pick) if (m > best) best = m;
        }
        catch (Exception e)
        {
            if (!_militiaWarned)
            {
                _militiaWarned = true;
                Plugin.L.LogWarning($"[breed] militia slots unreadable ({e.GetType().Name}: {e.Message}) - " +
                                    "the dog allowance falls back to its floor");
            }
        }

        if (found > 0 && (best != _militiaSlots || !_militiaLogged))
        {
            _militiaLogged = true;
            _militiaSlots = best;
            Plugin.L.LogInfo($"[breed] settlement militia slots: {best} -> dog allowance {MilitiaDogCapFor(best)} " +
                             $"({found} outlet(s) read, {owned} attached to a structure)");
        }
        else if (found == 0 && !_noOutletWarned)
        {
            _noOutletWarned = true;
            Plugin.L.LogWarning("[breed] no VillagerOutlet in the scene - the dog allowance stays on its floor " +
                                "until the villager structure loads; re-checked every 10s");
        }
        return _militiaSlots;
    }

    private static int MilitiaDogCap() => MilitiaDogCapFor(MilitiaSlots());

    private static int MilitiaDogCapFor(int slots)
    {
        float ratio = Cfg.BreedMilitiaRatio.Value;
        if (ratio <= 0f) return 0;
        int cap = slots > 0 ? Mathf.RoundToInt(slots * ratio) : 0;
        cap = Mathf.Max(cap, Cfg.BreedMilitiaMin.Value);
        int ceiling = Cfg.BreedMilitiaMax.Value;
        if (ceiling > 0) cap = Mathf.Min(cap, ceiling);
        return cap;
    }

    private static void Spawn(Kennel k, int key, ItemInfo info, Pet a, Pet b, float pair, float now)
    {
        ItemContainer container = null;
        ItemCollection inv = null;
        try
        {
            if (k.dogBoxContainerComponent != null) container = k.dogBoxContainerComponent.container;
            if (container != null) inv = container.Inventory;
        }
        catch (Exception e) { Plugin.L.LogWarning($"[breed] no box container on {NameOf(k)}: {e.GetType().Name}"); }

        if (inv == null) { Note(key, "kennel has no reachable dog-box container"); return; }

        Item pup = null;
        try { pup = info.CreateItem(); }
        catch (Exception e) { Plugin.L.LogWarning($"[breed] CreateItem({info.GetName()}) threw {e.GetType().Name}: {e.Message}"); }
        if (pup == null) { Note(key, "CreateItem returned null"); return; }

        // Order matters: the kennel's _AddDogBox reads both flags at add time.
        bool flagged = false;
        try { Kennel.SetMatureToItem(pup, false); flagged = !Kennel.IsMature(pup); }
        catch (Exception e) { Plugin.L.LogWarning($"[breed] could not clear the mature flag: {e.GetType().Name}"); }

        // Coat colour. A dog owns no pedigree: the coat is a single 0-1 float that lives on the box
        // item (Kennel.SetNormColorToItem) and that the kennel copies onto the dog's Pet.Color when
        // the box spawns. Because we mint the box ourselves, this is the one moment the pup's colour
        // can be decided - after the add it belongs to the kennel.
        try
        {
            float coat = -1f;
            string how = "";

            float ca = -1f, cb = -1f;
            try { if (a != null) ca = a.Color; } catch { }
            try { if (b != null) cb = b.Color; } catch { }

            if (Cfg.BreedInheritCoat.Value && ca >= 0f && cb >= 0f)
            {
                float mid = (ca + cb) * 0.5f;
                float jit = Mathf.Max(0f, Cfg.BreedCoatJitter.Value);
                float off = jit > 0f ? UnityEngine.Random.Range(-jit, jit) : 0f;
                coat = Mathf.Clamp01(mid + off);
                how = $"inherited {ca:0.00}+{cb:0.00} -> {coat:0.00} (drift {off:+0.00;-0.00})";

                float mut = Cfg.BreedCoatMutation.Value;
                if (mut > 0f && UnityEngine.Random.Range(0f, 1f) < mut)
                {
                    coat = UnityEngine.Random.Range(0f, 1f);
                    how = $"mutated away from {ca:0.00}+{cb:0.00} -> {coat:0.00}";
                }
            }
            else if (Cfg.BreedRandomColor.Value)
            {
                coat = UnityEngine.Random.Range(0f, 1f);
                how = $"rolled {coat:0.00} (inheritance off or no parent colour readable)";
            }

            if (coat >= 0f)
            {
                Kennel.SetNormColorToItem(pup, coat);
                float back = -1f;
                try { back = Kennel.GetNormColorFromItem(pup); } catch { }
                bool stuck = back >= 0f && Math.Abs(back - coat) <= 0.02f;
                Plugin.L.LogInfo($"[breed] coat: {how}; box reads {back:0.00}"
                                 + (stuck ? "" : "  <-- SETTER DID NOT STICK"));
            }
        }
        catch (Exception e) { Plugin.L.LogWarning($"[breed] coat roll failed: {e.GetType().Name}: {e.Message}"); }

        // A freshly created item can carry count 0. ItemCollection refuses such a stack outright
        // and returns 0 no matter what quantity is requested - measured live, `item count=0` while
        // the pen had three free slots and canAddItems=true. Set the count on the item itself.
        int setCount = -1;
        try { pup.count = 1; setCount = pup.count; }
        catch (Exception e) { Plugin.L.LogWarning($"[breed] could not set item count: {e.GetType().Name}"); }

        // quantity -1 is the API's "use the item's own count", so after the fix above either form
        // works; ask for 1 explicitly to keep the intent obvious.
        int added = 0;
        var addedList = new Il2CppSystem.Collections.Generic.List<Item>();
        try { added = inv.AddItems(pup, 1, container, addedList); }
        catch (Exception e) { Plugin.L.LogWarning($"[breed] AddItems(1) threw {e.GetType().Name}: {e.Message}"); }

        if (added <= 0)
        {
            try { added = inv.AddItems(pup, -1, container, addedList); }
            catch (Exception e) { Plugin.L.LogWarning($"[breed] AddItems(-1) threw {e.GetType().Name}: {e.Message}"); }
        }

        if (added <= 0)
        {
            string counted = "?";
            try { counted = pup.count.ToString(); } catch { }
            Note(key, $"container refused the box (item count={counted} after the forced set={setCount}, " +
                      $"pen had free slots and canAddItems=true) - the pup was not spawned");
            return;
        }

        bool stillPup = false;
        try { stillPup = !Kennel.IsMature(pup); } catch { }

        StartCooldown(k, key);
        ClearNote(key);

        Plugin.L.LogInfo($"[breed] pup: {NameOf(k)} bred {Name(a)} + {Name(b)} ({pair:0.#}m apart) -> " +
                         $"{SafeStr(() => info.GetName())} " +
                         $"(immature flag {(flagged ? "set" : "NOT set")}, added={added}, " +
                         $"post-add flag reads {(stillPup ? "immature" : "MATURE - the kennel may have " +
                         "spawned an adult; report this line")})");
    }

    // ---- gate diagnostics ---------------------------------------------------------------------

    /// <summary>
    /// Live gate state for every kennel, printed by the audit (backtick). Breeding only logs on state
    /// change, so a quiet log was ambiguous: this answers "why is nothing happening" outright.
    /// </summary>
    internal static string StatusText()
    {
        var sb = new StringBuilder();
        Kennel[] kennels;
        Pet[] pets;
        try { kennels = FindObjectsOfType<Kennel>(); pets = FindObjectsOfType<Pet>(); }
        catch { return "\n  unavailable"; }
        if (kennels == null || kennels.Length == 0) return "\n  no kennel in the world";
        float now = Time.unscaledTime;

        foreach (var k in kennels)
        {
            if (k == null) continue;
            int key = k.GetInstanceID();
            try
            {
                Scan(k, key, pets ?? Array.Empty<Pet>(), out int hosted, out var grown);

                // Pair distance and per-dog distances are measured over EVERY grown dog that belongs
                // here, not just the ones currently inside the area. The in-area filter is the thing
                // under suspicion, so reporting only the survivors hid the evidence: the audit said
                // closestPair=n/a while four grown dogs stood in the same yard.
                var placed = Placed(pets ?? Array.Empty<Pet>(), k, key);
                float pair = placed.Count >= 2 ? ClosestPair(placed, out _, out _) : -1f;
                var dists = new StringBuilder();
                Vector3 anchor = Anchor(k);
                foreach (var p in placed)
                {
                    if (dists.Length > 0) dists.Append(',');
                    dists.Append(FlatDistance(SafePos(p), anchor).ToString("0"));
                }

                string cd = OnCooldown(k, key, out float cd2) ? $"{cd2:0}s" : "ready";
                string species = _boxInfo.TryGetValue(key, out var info) && info != null
                    ? SafeStr(() => info.GetName()) : "unknown";
                string last = _lastReason.TryGetValue(key, out var r) ? r : "none";
                string pairText = pair < 0f ? "n/a" : pair.ToString("0.#") + "m";

                sb.Append($"\n  {NameOf(k)}: enabled={Cfg.BreedEnabled.Value} hosted={hosted} " +
                          $"grownInArea={grown.Count} area={AreaRadius(k):0}m pairNeed={PairRadius():0}m " +
                          $"closestPair={pairText} cooldown={cd} food={FoodCount(k)}/{Cfg.BreedMinFood.Value} " +
                          $"cap={Cfg.BreedCap.Value} species={species}");
                sb.Append($"\n    grown distances from pen: [{dists}] m  (area {AreaRadius(k):0}m, pair need {PairRadius():0}m)");
                sb.Append($"\n    last reason: {last}");
            }
            catch (Exception e)
            {
                sb.Append($"\n  {NameOf(k)}: gate read failed ({e.GetType().Name}: {e.Message})");
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// One pass over the pets that answers "who belongs here, and are two grown ones together in the
    /// permitted area". Shared by the breeding loop and the audit so the two can never disagree.
    /// </summary>
    private static void Scan(Kennel k, int key, Pet[] pets, out int hosted, out List<Pet> grown)
    {
        hosted = 0;
        grown = new List<Pet>();
        float area = AreaRadius(k);

        foreach (var p in pets)
        {
            if (p == null) continue;
            try
            {
                if (p.IsDead) continue;
                if (!IsAssigned(p, k, key)) continue;
                hosted++;                       // pups count toward the cap but never breed
                if (!p.IsMature) continue;
                if (!InArea(p, k, area)) continue;
                grown.Add(p);
            }
            catch { }
        }
    }

    private static List<Pet> Placed(Pet[] pets, Kennel k, int key)
    {
        var list = new List<Pet>();
        foreach (var p in pets)
        {
            if (p == null) continue;
            try
            {
                if (p.IsDead || !p.IsMature) continue;
                if (!IsAssigned(p, k, key)) continue;
                list.Add(p);
            }
            catch { }
        }
        return list;
    }

    private static float ClosestPair(List<Pet> pets, out Pet a, out Pet b)
    {
        a = pets[0];
        b = pets.Count > 1 ? pets[1] : pets[0];
        float best = float.MaxValue;
        for (int i = 0; i < pets.Count; i++)
        {
            for (int j = i + 1; j < pets.Count; j++)
            {
                float d = FlatDistance(SafePos(pets[i]), SafePos(pets[j]));
                if (d < best) { best = d; a = pets[i]; b = pets[j]; }
            }
        }
        return best == float.MaxValue ? 0f : best;
    }

    // ---- area ---------------------------------------------------------------------------------

    /// <summary>
    /// Radius of the region a dog must stand in to count for this kennel. kennelPremiseCollider was the
    /// first answer and it is too small to use alone: on Aelith's kennel it measures 5m across, yet the
    /// released dogs demonstrably roam further, so the gate flickered between 0 and 1 grown dogs in area
    /// and could never see a pair. Breeding/MaxRoam therefore sets a FLOOR on the area - an explicit
    /// "how far from the pen still counts" instead of an inference from a collider that describes the
    /// pen, not the yard. 0 restores collider-only behaviour.
    /// </summary>
    private static float AreaRadius(Kennel k)
    {
        float premise = 0f;
        try
        {
            var col = k.kennelPremiseCollider;
            if (col != null && col.enabled)
            {
                var b = col.bounds;
                premise = Mathf.Max(Mathf.Max(b.extents.x, b.extents.z), 2f);
            }
        }
        catch { }

        float roam = 0f;
        try { roam = Cfg.BreedRoam.Value; } catch { }
        if (roam > 0f) return Mathf.Max(premise, roam);
        return premise >= 2f ? premise : 30f;
    }

    /// <summary>The point the area is measured from: the premise collider's centre when there is one.</summary>
    private static Vector3 Anchor(Kennel k)
    {
        try
        {
            var col = k.kennelPremiseCollider;
            if (col != null && col.enabled) return col.bounds.center;
        }
        catch { }
        return SafePos(k);
    }

    private static bool InArea(Pet p, Kennel k, float area)
    {
        // Flat distance from the pen, not Bounds.Contains: a dog's pivot sits at its feet, a pen is
        // rarely on dead-flat ground, and once the area is wider than the collider the box test cannot
        // express it at all.
        return FlatDistance(SafePos(p), Anchor(k)) <= area;
    }


    private static float PairRadius()
    {
        float r = 0f;
        try { r = Cfg.BreedRadius.Value; } catch { }
        return r > 0f ? r : 20f;
    }

    private static float HomeLinkRadius(Kennel k)
    {
        return Mathf.Max(AreaRadius(k), 15f);
    }

    private static Vector3 SafePos(Component c)
    {
        try { return c != null ? c.transform.position : Vector3.zero; }
        catch { return Vector3.zero; }
    }

    private static float FlatDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    // ---- assignment ---------------------------------------------------------------------------

    private static bool IsAssigned(Pet p, Kennel k, int key)
    {
        int petId = 0;
        try { petId = p.UniquePetId; } catch { }

        if (petId > 0)
        {
            // A home already on record wins outright, including when it is a DIFFERENT kennel:
            // falling through on a known-elsewhere dog is how a wandering neighbour gets counted here.
            if (_petOfKennel.TryGetValue(petId, out var home)) return home == key;

            // Learn the link whenever the game is willing to state it.
            try
            {
                if (p.TryGetHostKennel(out var host) && host != null)
                {
                    int hkey = host.GetInstanceID();
                    _petOfKennel[petId] = hkey;
                    TryLearnNetId(host, hkey, p);
                    return hkey == key;
                }
            }
            catch { }
        }

        // Durable tier: the networked kennel id, which outlives release.
        if (_kennelNetId.TryGetValue(key, out var net) && !string.IsNullOrEmpty(net))
        {
            try { if (string.Equals(p.KennelId.ToString(), net, StringComparison.Ordinal)) return true; }
            catch { }
        }

        // Last resort, and the one that makes a plain reload work: a released dog still reports the
        // position of whatever it guards, which is this kennel. Only consulted when the stronger tiers
        // cannot name a home at all.
        if (petId > 0)
        {
            try
            {
                if (p.TryGetHostPosition(out var hp) && FlatDistance(hp, SafePos(k)) <= HomeLinkRadius(k))
                {
                    _petOfKennel[petId] = key;
                    return true;
                }
            }
            catch { }
        }

        return false;
    }

    private static void TryLearnNetId(Kennel k, int key, Pet p)
    {
        try
        {
            string net = p.KennelId.ToString();
            if (!string.IsNullOrEmpty(net) && !_kennelNetId.ContainsKey(key)) _kennelNetId[key] = net;
        }
        catch { }
    }

    // ---- small helpers ------------------------------------------------------------------------

    /// <summary>
    /// Species for the pup. A first play-test (2026-12-25) proved the naive version wrong: the dog-box
    /// container also holds food, the old "take the first item" scan learned
    /// <c>Item_Food_RedMeatRaw</c> as the species, and a breeding attempt would have minted raw meat as a
    /// pup. So the scan is name-filtered now - only an item that calls itself a dog box can teach the
    /// species - and the _AddDogBox prefix (which needs no filter at all, because the game's own filter
    /// called it) stays the most reliable route. The scan exists for the reload case: after a restart
    /// nothing has been handed to _AddDogBox yet, and without it the gate would wait for a box to be
    /// re-inserted by hand every session.
    /// </summary>
    private static void LearnSpecies(Kennel k, int key)
    {
        if (_boxInfo.TryGetValue(key, out var known) && known != null) return;
        try
        {
            var comp = k.dogBoxContainerComponent;
            var container = comp != null ? comp.container : null;
            if (container != null)
            {
                // Ask the BOX, not the kennel's ItemCollection: the collection spans every container in
                // the kennel and is what once reported the trough's raw meat as a dog box. GetItemsToList
                // on the container itself is the call already proven in the audit.
                var items = new Il2CppSystem.Collections.Generic.List<Item>();
                try { container.GetItemsToList(items); } catch { items = null; }

                if (items != null)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        Item item = null;
                        try { item = items[i]; } catch { continue; }
                        if (item == null || item.info == null) continue;
                        string name = SafeStr(() => item.info.GetName());
                        if (name.IndexOf("DogBox", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            _boxInfo[key] = item.info;
                            Plugin.L.LogInfo($"[breed] species learned from the pen's own slot: {name}");
                            return;
                        }
                    }
                }
            }

            // Cold start: the pen is empty until a pup matures, and after that it stays empty, so a
            // reload could never learn a species from it again. The item database answers instead.
            var fromDb = DogBoxFromDatabase();
            if (fromDb != null)
            {
                _boxInfo[key] = fromDb;
                Plugin.L.LogInfo($"[breed] species from the item database: {SafeStr(() => fromDb.GetName())}");
            }
        }
        catch { }
    }

    /// <summary>
    /// The species a pup is minted from, resolved from the game's own item database so that a session
    /// that never sees a dog box inserted still knows what to spawn. Cached for the session; the name
    /// filter is "DogBox" and it is deliberately strict, because the same database holds the food
    /// trough's raw meat that a careless scan once adopted as a species.
    /// </summary>
    private static ItemInfo DogBoxFromDatabase()
    {
        if (_dogBoxTemplate != null) return _dogBoxTemplate;
        try
        {
            var mgr = FindObjectOfType<ItemDatabaseManager>();
            var db = mgr != null ? mgr.Database : null;
            var list = db != null ? db.CompleteItemInfoList : null;
            var infos = list != null ? list.itemInfoList : null;
            if (infos == null) return null;

            for (int i = 0; i < infos.Count; i++)
            {
                ItemInfo info = null;
                try { info = infos[i]; } catch { continue; }
                if (info == null) continue;
                string name = SafeStr(() => info.GetName());
                if (!string.IsNullOrEmpty(name) &&
                    name.IndexOf("DogBox", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _dogBoxTemplate = info;
                    return info;
                }
            }
        }
        catch { }
        return null;
    }


    // ---- cooldown, persisted ---------------------------------------------------------------

    private static long NowTicks() => DateTime.UtcNow.Ticks;

    /// <summary>The kennel has no NetworkId of its own; the durable id is learned from a pet that
    /// names it (<see cref="RememberKennelNetId"/>), which is also how assignment is proven.</summary>
    private static string NetKey(Kennel k)
    {
        try
        {
            return _kennelNetId.TryGetValue(k.GetInstanceID(), out var n)
                   && !string.IsNullOrEmpty(n) && n != "0"
                ? "net:" + n
                : null;
        }
        catch { return null; }
    }

    private static string InstKey(int key) => "inst:" + key;

    private static void EnsureCooldownLoaded()
    {
        if (_coolLoaded) return;
        _coolLoaded = true;
        try
        {
            _coolFile = Path.Combine(BepInEx.Paths.ConfigPath,
                                     "com.aelith.aska.wulfar_ascendant.cooldowns.txt");
            if (!File.Exists(_coolFile)) return;

            long now = NowTicks();
            int restored = 0, dropped = 0;
            foreach (var raw in File.ReadAllLines(_coolFile))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                string k2 = line.Substring(0, tab);
                if (!long.TryParse(line.Substring(tab + 1), out long exp)) continue;

                // "inst:" keys belong to a dead session - the instance id means something else now.
                if (k2.StartsWith("inst:", StringComparison.Ordinal))
                    continue;
                if (exp <= now) { dropped++; continue; }
                _coolUntilUtc[k2] = exp;
                restored++;
            }
            if (restored > 0)
                Plugin.L.LogInfo($"[breed] cooldown restored from disk: {restored} kennel(s) still cooling"
                                 + (dropped > 0 ? $", {dropped} expired entry(ies) dropped" : ""));
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"[breed] cooldown store unreadable: {e.GetType().Name}: {e.Message}");
        }
    }

    private static void SaveCooldown()
    {
        try
        {
            EnsureCooldownLoaded();
            if (_coolFile == null) return;
            long now = NowTicks();
            var sb = new StringBuilder();
            sb.AppendLine("# kennel cooldowns, UTC ticks of expiry - safe to delete");
            foreach (var kv in _coolUntilUtc)
            {
                if (kv.Key.StartsWith("inst:", StringComparison.Ordinal)) continue;  // session-only
                if (kv.Value <= now) continue;
                sb.Append(kv.Key).Append('\t').Append(kv.Value).Append('\n');
            }
            File.WriteAllText(_coolFile, sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"[breed] could not save cooldown: {e.GetType().Name}: {e.Message}");
        }
    }

    private static bool OnCooldown(Kennel k, int key, out float secondsLeft)
    {
        EnsureCooldownLoaded();
        secondsLeft = 0f;
        long now = NowTicks();
        string net = NetKey(k);

        if (net != null && _coolUntilUtc.TryGetValue(net, out long e1) && e1 > now)
        {
            secondsLeft = (float)TimeSpan.FromTicks(e1 - now).TotalSeconds;
            return true;
        }
        if (_coolUntilUtc.TryGetValue(InstKey(key), out long e2) && e2 > now)
        {
            secondsLeft = (float)TimeSpan.FromTicks(e2 - now).TotalSeconds;
            return true;
        }
        return false;
    }

    private static void StartCooldown(Kennel k, int key)
    {
        long exp = NowTicks() + (long)(Mathf.Max(0f, Cfg.BreedCooldown.Value) * 60f * TimeSpan.TicksPerSecond);
        _coolUntilUtc[InstKey(key)] = exp;
        string net = NetKey(k);
        if (net != null) _coolUntilUtc[net] = exp;
        SaveCooldown();
    }

    /// <summary>Dog boxes sitting in the pen that have not spawned yet. They count toward the cap:
    /// the kennel removes a box from the container only once the dog exists, so a queued litter is
    /// invisible to a pets-only count and the pen would overshoot.</summary>
    private static int PenBoxCount(Kennel k)
    {
        try
        {
            var comp = k.dogBoxContainerComponent;
            var container = comp != null ? comp.container : null;
            return container != null ? container.GetItemCount() : 0;
        }
        catch { return 0; }
    }

    private static int FoodCount(Kennel k)
    {
        try
        {
            var comp = k.foodContainerComponent;
            var container = comp != null ? comp.container : null;
            return container != null ? container.GetItemCount() : 0;
        }
        catch { return 0; }
    }



    private static void Note(int key, string reason)
    {
        if (_lastReason.TryGetValue(key, out var prev) && prev == reason) return;
        _lastReason[key] = reason;
        Plugin.L.LogInfo($"[breed] waiting: {reason}");
    }

    private static void ClearNote(int key) => _lastReason.Remove(key);

    private static string SafeStr(Func<string> f)
    {
        try { return f() ?? "?"; } catch (Exception e) { return "ERR " + e.GetType().Name; }
    }

    private static string Name(Pet p)
    {
        if (p == null) return "pet";
        try { return p.gameObject != null ? p.gameObject.name : "pet"; } catch { return "pet"; }
    }

    private static string NameOf(Kennel k)
    {
        if (k == null) return "kennel";
        try { return k.gameObject != null ? k.gameObject.name : "kennel"; } catch { return "kennel"; }
    }
}

/// <summary>
/// Every kennel that has ever housed a pet names it, which is the only route to a kennel's NetworkId:
/// Structure.Ids carries no such field, but the pet it hosts holds KennelId already resolved.
/// </summary>
[HarmonyPatch(typeof(Kennel), nameof(Kennel.AddHostedPet))]
internal static class PatchAddHostedPet
{
    private static void Postfix(Kennel __instance, Pet pet)
    {
        try
        {
            if (__instance == null || pet == null) return;
            int key = __instance.GetInstanceID();
            BreedingDriver.RememberPetOfKennel(pet.UniquePetId, key);
            BreedingDriver.RememberKennelNetId(key, pet.KennelId.ToString());
        }
        catch { }
    }
}

/// <summary>
/// A box landing in the kennel's box slot is the single most informative moment in the whole pillar:
/// it names the species this kennel handles and it is the moment maturity/colour are decided. Logged
/// because catching a wild pup in a cage produces exactly this event, which is the data we are
/// waiting for.
/// </summary>
[HarmonyPatch(typeof(Kennel), "_AddDogBox")]
internal static class PatchAddDogBox
{
    private static void Prefix(Kennel __instance, Item box)
    {
        try
        {
            if (__instance == null || box == null) return;
            int key = __instance.GetInstanceID();
            BreedingDriver.RememberSpecies(key, box.info);

            string name = "?";
            string mature = "?", female = "?", color = "?";
            try { if (box.info != null) name = box.info.GetName(); } catch { }
            try { mature = Kennel.IsMature(box).ToString(); } catch { }
            try { female = Kennel.IsFemale(box).ToString(); } catch { }
            try { color = Kennel.GetNormColorFromItem(box).ToString("0.###"); } catch { }

            Plugin.L.LogInfo($"[breed] box into {NameOf(__instance)}: {name} " +
                             $"mature={mature} female={female} color={color}");
        }
        catch { }
    }

    private static string NameOf(Kennel k)
    {
        try { return k.gameObject != null ? k.gameObject.name : "kennel"; } catch { return "kennel"; }
    }
}
