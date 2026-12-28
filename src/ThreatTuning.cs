using System;
using System.Collections.Generic;
using SandSailorStudio.Attributes;
using SSSGame;
using UnityEngine;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Threat (aggro) axis for the companion.
///
/// ASKA scores every candidate as an `SSSGame.Combat.Threat`: a utility value built from
/// `Damage` (weight of damage the creature dealt), `Seen`, `Unreachable`, distance via
/// `GetTargetingUtilityScore(distance, maxDistance: 30)`, decaying over `c_keepCachedTime`.
/// Creatures carry `Attribute_ThreatScore` (id 18) as their own multiplier on that score, and the
/// AI gates target acquisition on it through `FSM_HasTargetGotThreatScore` / `FSM_IsTargetThreat`.
///
/// So the honest lever is not "make mobs hit the dog" - it is the dog's own threat score. This adds
/// a MULTIPLY modifier to that attribute instead of calling SetValue, because SetValue overwrites
/// the base the game computed and would silently delete any buff or debuff stacked on it.
///
/// Deliberately conservative: retention, not generation. A companion that out-threats the player
/// without a health pool of its own is a corpse with a nice bark, so the default is 1.5x, and 1.0
/// is exactly vanilla.
/// </summary>
internal static class ThreatTuning
{
    internal const int ThreatAttrId = 18;        // Attribute_ThreatScore

    private static readonly HashSet<IntPtr> Done = new();
    private static bool _missingNoted;
    private static bool _failNoted;

    internal static void TryApply(Pet pet)
    {
        if (pet == null) return;
        if (!Cfg.ThreatTuningEnabled.Value) return;

        float mul = Cfg.DogThreatMultiplier.Value;
        if (mul <= 0f || Math.Abs(mul - 1f) < 0.001f) return;

        IntPtr key;
        try { key = pet.Pointer; } catch { return; }
        if (key == IntPtr.Zero || Done.Contains(key)) return;

        try
        {
            var am = Inheritance.ManagerFor(pet);
            if (am == null) return;              // not built yet - the driver retries

            int id = ThreatAttrId;
            bool has = false;
            try { has = am.HasAttribute(ref id); } catch { }
            if (!has)
            {
                Done.Add(key);
                if (!_missingNoted)
                {
                    _missingNoted = true;
                    Plugin.L.LogInfo($"[tune] threat: no attribute {ThreatAttrId} on the pet. " +
                                     "Measured 0.3.1: attribute 18 is absent on EVERY creature - dogs " +
                                     "15, villagers 10, mobs 5 all report ThreatScore without it - so " +
                                     "ThreatScore is not stored there and a multiplier on attr 18 can " +
                                     "never move it. Threat axis remains a no-op; see BACKLOG 11.");
                }
                return;
            }

            var attr = am.GetAttribute(ThreatAttrId);
            if (attr == null) { Done.Add(key); return; }

            float before = -1f;
            try { before = attr.GetValue(); } catch { }

            attr.AddModifier(new AttributeModifier(mul, ModifierOperation.MULTIPLY));
            Done.Add(key);

            float after = -1f;
            try { after = attr.GetValue(); } catch { }

            Plugin.L.LogInfo($"[tune] threat x{mul:0.##} on dog: attr {ThreatAttrId} " +
                             $"{before:0.###} -> {after:0.###}");
        }
        catch (Exception e)
        {
            if (_failNoted) return;
            _failNoted = true;
            Plugin.L.LogWarning($"[tune] threat axis failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Forgets instance state so a re-spawned dog gets the modifier again.</summary>
    internal static void Reset() => Done.Clear();
}

/// <summary>
/// Applies the threat axis once the pet actually exists. Same shape as the other drivers: a plain
/// poll on a registered Il2Cpp MonoBehaviour, because there is no pet-spawned callback reachable
/// from the managed side (those are Fusion network hooks).
/// </summary>
public class ThreatDriver : MonoBehaviour
{
    public ThreatDriver(IntPtr ptr) : base(ptr) { }

    private float _next;

    private void Update()
    {
        // The targeting probe is read-only and independent of the threat axis, so it ticks even
        // when ThreatTuning is off.
        try { TargetProbe.Tick(); } catch { }

        if (!Cfg.ThreatTuningEnabled.Value) return;

        float now = Time.unscaledTime;
        if (now < _next) return;
        _next = now + 2f;

        try
        {
            var all = UnityEngine.Object.FindObjectsOfType<Pet>();
            if (all == null) return;
            foreach (var p in all)
            {
                PetSurvival.TryApply(p);        // vitality floor + pet threat, config-gated inside
                PetIdentityProbe.TryDump(p);    // dev-only, config-gated inside
                ThreatTuning.TryApply(p);
            }
        }
        catch { }
    }
}
