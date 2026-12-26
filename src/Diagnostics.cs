using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using SandSailorStudio.Attributes;
using SSSGame;
using SSSGame.Combat;
using UnityEngine;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Read-only measurement. This file never writes a single field on the game's data - no
/// attributes, no assets, no save state. It exists so the open questions in
/// docs/DESIGN-pups-rebuild.md section 8 can be answered with arithmetic instead of vibes.
///
/// Why it exists: v0.1.0 rewrites four fields on Moveset_DogCombatLeveling and we can prove the
/// rewrite happened (it logs). We cannot prove what those fields DO. Three plausible shapes for
/// damage-versus-expertise all fit the decompiled stub, and they diverge by an order of magnitude
/// once expertise passes 25:
///
///   (a) damage = base + weight * expertise           -> expertise 100 gives base + 33
///   (b) damage = base * (1 + weight)^expertise        -> expertise 100 gives base * 5.9e13 (absurd)
///   (c) damage = base * weight * curve(exp / cap)     -> cap 100 makes expertise 25 WEAKER than
///                                                        vanilla's cap 25 (0.76x versus 2.0x)
///
/// (c) is the dangerous one: it would make v0.1.0 a nerf. A playtest can feel that but cannot
/// measure it, because expertise drifts during a fight and is hidden from the UI. So we log the
/// damage pipeline's own numbers: DamageData carries the ingredients AND the result, which means
/// one bite settles which shape the game uses.
///
/// Attribute ids: 2245 dog combat expertise (VariableAttribute, hidden), 316 dog combat
/// proficiency (Attribute, visible).
/// </summary>
internal static class ProbeIds
{
    internal const int Expertise = 2245;
    internal const int DogCombat = 316;
}

/// <summary>Shared emit path for both damage patches.</summary>
internal static class DamageProbeCore
{
    private static InteractionMoveset _dogMoveset;
    private static bool _movesetScanned;

    internal static float DogCap()
    {
        var m = DogMoveset();
        if (m == null) return -1f;
        try { return m.levelingPath != null ? m.levelingPath.expertiseCap : -1f; }
        catch { return -1f; }
    }

    private static InteractionMoveset DogMoveset()
    {
        if (_movesetScanned) return _dogMoveset;
        _movesetScanned = true;
        try
        {
            var all = Resources.FindObjectsOfTypeAll<InteractionMoveset>();
            if (all == null) return null;
            foreach (var m in all)
            {
                if (m == null) continue;
                string n;
                try { n = m.name; } catch { continue; }
                if (n == "Moveset_DogCombatLeveling") { _dogMoveset = m; break; }
            }
        }
        catch { }
        return _dogMoveset;
    }

    /// <summary>The multiplier curve evaluated at exp/cap - the whole point of shape (c).</summary>
    internal static float CurveAt(float expertise)
    {
        var m = DogMoveset();
        float cap = DogCap();
        if (m == null || cap <= 0f || expertise < 0f) return -1f;
        try
        {
            var c = m.expertiseCapMultiplierCurve;
            return c != null ? c.Evaluate(Mathf.Clamp01(expertise / cap)) : -1f;
        }
        catch { return -1f; }
    }

    internal static float Weight0()
    {
        var m = DogMoveset();
        try
        {
            var w = m != null ? m.attributeWeights : null;
            return w != null && w.Length > 0 ? w[0]._value : -1f;
        }
        catch { return -1f; }
    }

    /// <summary>
    /// Dumps the moveset the GAME is actually using right now - after any rewrite. This is the
    /// proof line: it reports the loaded asset, not what we believe we set.
    /// </summary>
    internal static void DumpMoveset()
    {
        var m = DogMoveset();
        if (m == null)
        {
            Plugin.L.LogWarning("[probe] dog moveset not found - no live numbers to report.");
            return;
        }

        try
        {
            var path = m.levelingPath;
            string curve;
            try
            {
                var c = m.expertiseCapMultiplierCurve;
                var keys = c != null ? c.keys : null;
                var parts = new List<string>(keys?.Length ?? 0);
                if (keys != null)
                    for (int i = 0; i < keys.Length; i++)
                        parts.Add($"{keys[i].time:0.##}->{keys[i].value:0.###}");
                curve = parts.Count > 0 ? string.Join(", ", parts) : "none";
            }
            catch (Exception e) { curve = $"unreadable ({e.GetType().Name})"; }

            string weights;
            try
            {
                var w = m.attributeWeights;
                weights = w != null && w.Length > 0 ? $"{w.Length}x{w[0]._value:0.####}" : "none";
            }
            catch (Exception e) { weights = $"unreadable ({e.GetType().Name})"; }

            Plugin.L.LogInfo($"[probe] {m.name} LIVE: expertiseCap={(path != null ? path.expertiseCap : -1f):0.#} " +
                             $"gainMult={m.expertiseGainMultiplier:0.###} weight={weights} " +
                             $"curve=[{curve}] baseUnarmed={m.baseUnarmedDamage:0.###} mult={m.damageMultiplier:0.###}");

            // The probe reports whichever instance it found first, but a live dog bite arrives at
            // 5.00 base while this asset says baseUnarmed=2 - so there is more than one dog moveset
            // in memory and at least one of them is not the one printed above. List every dog-ish
            // moveset, with its pointer, so the one the dog actually swings can be identified.
            try
            {
                float Num(Func<float> f) { try { return f(); } catch { return float.NaN; } }

                var all = Resources.FindObjectsOfTypeAll<InteractionMoveset>();
                var dogish = new List<string>();
                if (all != null)
                {
                    foreach (var x in all)
                    {
                        if (x == null) continue;
                        string xn;
                        try { xn = x.name; } catch { continue; }
                        if (string.IsNullOrEmpty(xn) || !xn.Contains("Dog")) continue;
                        string ptr;
                        try { ptr = x.Pointer.ToInt64().ToString("x"); } catch { ptr = "?"; }
                        dogish.Add($"{xn}({ptr}) baseUnarmed={Num(() => x.baseUnarmedDamage):0.###} " +
                                   $"mult={Num(() => x.damageMultiplier):0.###} " +
                                   $"cap={Num(() => x.levelingPath != null ? x.levelingPath.expertiseCap : -1f):0.#}");
                    }
                }
                Plugin.L.LogInfo($"[probe] dog movesets in memory: {dogish.Count}" +
                                 (dogish.Count > 0 ? "\n    " + string.Join("\n    ", dogish) : ""));
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning($"[probe] moveset inventory failed: {e.GetType().Name}");
            }
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"[probe] moveset dump failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// DamageData.damageDealer/damageReceiver are typed as IDamageDealer/IDamageReceiver, and the
    /// interop layer hands those back as interface proxies. An interface proxy is NOT a Component,
    /// so `is Component` is always false and every pet event silently fell through to the
    /// unattributed bucket in 0.1.1. TryCast walks to the real native object first.
    /// </summary>
    private static Component AsComponent(object o)
    {
        if (o is Component c) return c;
        if (o is Il2CppObjectBase b)
        {
            try
            {
                var asComp = b.TryCast<Component>();
                if (asComp != null) return asComp;
            }
            catch { }
        }
        return null;
    }

    internal static Pet PetFrom(object dealerOrReceiver)
    {
        if (dealerOrReceiver is null) return null;
        try
        {
            if (dealerOrReceiver is Pet p) return p;
            var c = AsComponent(dealerOrReceiver);
            if (c is Pet pc) return pc;                       // the dog itself as the participant
            return c != null ? c.GetComponentInParent<Pet>() : null;
        }
        catch { return null; }
    }

    internal static string IdOf(Component c)
    {
        try { return $"{c.gameObject.name}#{c.GetInstanceID()}"; }
        catch { return "?"; }
    }

    /// <summary>
    /// Names what a participant really is. Two dogs share the prefab name "Dog(Clone)", so the
    /// instance id is the only thing that can tell them apart - 0.1.1 logged a drop from
    /// expertise 31.7 to 1.8 and there was no way to know if that was a reset or a second dog.
    /// </summary>
    internal static string Describe(object o)
    {
        if (o is null) return "null";
        try
        {
            if (o is Pet direct) return $"pet:{IdOf(direct)}";

            if (o is Il2CppObjectBase b)
            {
                try
                {
                    var chr = b.TryCast<Character>();
                    if (chr != null)
                    {
                        var onChar = chr.GetComponentInParent<Pet>();
                        return onChar != null ? $"pet:{IdOf(onChar)}" : $"char:{IdOf(chr)}";
                    }
                }
                catch { }
            }

            var c = AsComponent(o);
            if (c != null)
            {
                if (c is Pet pc) return $"pet:{IdOf(pc)}";
                var owner = c.GetComponentInParent<Pet>();
                if (owner != null) return $"pet-part[{c.GetType().Name}]:{IdOf(owner)}";
                return $"comp[{c.GetType().Name}]:{IdOf(c)}";
            }
        }
        catch { }
        return TypeOf(o);
    }

    /// <summary>
    /// Reads a pet's live expertise/proficiency. The interop layer exposes the game's `in int`
    /// parameters as `ref int`, so the ids must be locals - they cannot be consts at the call site.
    /// Returns false when the object has no attribute 2245, which is also our pet test.
    /// </summary>
    internal static bool ReadStats(Pet pet, out float expertise, out float dogCombat)
    {
        expertise = -1f;
        dogCombat = -1f;
        if (pet == null) return false;

        var am = pet.GetAttributeManager();
        if (am == null) return false;

        int expId = ProbeIds.Expertise;
        if (am.HasVariableAttribute(ref expId))
            expertise = am.GetVariableAttribute(ref expId).GetValue();

        int dcId = ProbeIds.DogCombat;
        if (am.HasAttribute(ref dcId))
            dogCombat = am.GetAttribute(dcId).GetValue();

        return expertise >= 0f;
    }

    private const int AnySample = 40;
    private static int _anyLogged;

    internal static string TypeOf(object o)
    {
        try { return o is null ? "null" : o.GetType().Name; }
        catch { return "?"; }
    }

    /// <summary>First unfiltered events, so a missed pet test still names the real participants.</summary>
    internal static void EmitUnfiltered(DamageData d, Pet dealerPet, Pet victimPet)
    {
        if (_anyLogged >= AnySample) return;
        _anyLogged++;
        Plugin.L.LogInfo($"[dmg-any] {Describe(d.damageDealer)} -> {Describe(d.damageReceiver)}: " +
                         $"base={d.baseDamage:0.####} bonus={d.attributeBonus:0.####} " +
                         $"mult={d.damageMultiplier:0.####} result={d.result:0.####}");
    }

    internal static void Emit(DamageData d)
    {
        if (!Cfg.LogDamage.Value || d == null) return;

        try
        {
            var dealerPet = PetFrom(d.damageDealer);
            var victimPet = PetFrom(d.damageReceiver);

            if (dealerPet == null && victimPet == null)
            {
                // Hedge: if pet detection ever misses, the first events still show what the
                // pipeline actually reports - real participant types, base damage and result -
                // so a run is never wasted. Capped, because combat is noisy.
                EmitUnfiltered(d, dealerPet, victimPet);
                return;
            }

            string who = $"{Describe(d.damageDealer)} -> {Describe(d.damageReceiver)}";

            var pet = dealerPet ?? victimPet;
            float exp = -1f, dc = -1f, cap = DogCap();
            ReadStats(pet, out exp, out dc);
            float curve = CurveAt(exp);
            float weight = Weight0();
            float t = cap > 0f && exp >= 0f ? Mathf.Clamp01(exp / cap) : -1f;

            // The ingredients, the result, and the curve the game itself would apply at this
            // expertise. Compare `result` against base, base+bonus, and base*weight*curve:
            // whichever matches is the shape, and it takes one bite per expertise tier to see.
            Plugin.L.LogInfo($"[dmg] {who}: base={d.baseDamage:0.####} bonus={d.attributeBonus:0.####} " +
                             $"mult={d.damageMultiplier:0.####} result={d.result:0.####} " +
                             $"| exp={exp:0.###} cap={cap:0.#} t={t:0.####} curve={curve:0.####} " +
                             $"w={weight:0.####} dogCombat={dc:0.###}");
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"[dmg] probe failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Periodic per-pet stat readout - proves expertise crosses the old cap of 25.</summary>
    internal static void ScanPets(Dictionary<int, float> last)
    {
        AttributeManager[] all;
        try { all = Resources.FindObjectsOfTypeAll<AttributeManager>(); }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"[probe] attribute scan failed: {e.GetType().Name}: {e.Message}");
            return;
        }
        if (all == null) return;

        float cap = DogCap();
        foreach (var am in all)
        {
            if (am == null) continue;
            try
            {
                // Only pets carry expertise (2245). No name matching, no hardcoded "Wulfar".
                var pet = am.GetComponent<Pet>();
                if (!ReadStats(pet, out float exp, out float dc)) continue;

                int id;
                try { id = pet.GetInstanceID(); } catch { id = am.GetInstanceID(); }

                float prev = -1f;
                bool known = last.TryGetValue(id, out prev);
                if (known && Mathf.Abs(exp - prev) < 0.05f) continue;   // quiet unless it moved
                last[id] = exp;

                string nm = pet.gameObject != null ? pet.gameObject.name : am.gameObject.name;
                // A drop is either a new dog or a real reset; the instance id says which. Without
                // it, two dogs sharing the prefab name look like one dog losing all its expertise.
                string tag = !known ? "first"
                           : exp < prev - 0.5f ? "RESET or a different dog"
                           : $"{exp - prev:+0.0;-0.0}";
                Plugin.L.LogInfo($"[probe] {nm}#{id}: expertise {exp:0.0}" +
                                 (cap > 0f ? $"/{cap:0.0}" : string.Empty) +
                                 $" ({tag}) dogCombat {dc:0.0}");
            }
            catch { /* one disposed object must not kill the sweep */ }
        }
    }
}

[HarmonyPatch(typeof(Character), "TakeDamage", new[] { typeof(DamageData) })]
internal static class DamageProbeCharacter
{
    [HarmonyPostfix]
    private static void Postfix(DamageData __0)
    {
        DamageProbeCore.Emit(__0);
    }
}

// PlayerCharacter overrides TakeDamage and does not chain to the base, so it needs its own patch -
// without this, a dog biting a player (co-op, or a spooked guard dog) would log nothing.
[HarmonyPatch(typeof(PlayerCharacter), "TakeDamage", new[] { typeof(DamageData) })]
internal static class DamageProbePlayer
{
    [HarmonyPostfix]
    private static void Postfix(DamageData __0)
    {
        DamageProbeCore.Emit(__0);
    }
}

/// <summary>Drives the periodic readout. Self-gating: costs nothing while both levers are off.</summary>
public class DogProbe : MonoBehaviour
{
    public DogProbe(IntPtr ptr) : base(ptr) { }

    private readonly Dictionary<int, float> _last = new();
    private float _next;
    private bool _dumped;

    private void Update()
    {
        if (!Cfg.LogDogStats.Value && !Cfg.LogDamage.Value) return;

        float now = Time.unscaledTime;
        if (now < _next) return;
        _next = now + Mathf.Max(2f, Cfg.DogStatsInterval.Value);

        if (!_dumped)
        {
            _dumped = true;
            DamageProbeCore.DumpMoveset();
        }

        if (Cfg.LogDogStats.Value) DamageProbeCore.ScanPets(_last);
    }
}
