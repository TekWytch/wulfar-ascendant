using System;
using System.Collections.Generic;
using SandSailorStudio.Attributes;
using SSSGame;
using UnityEngine;
using SssAttribute = SandSailorStudio.Attributes.Attribute;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Dog survival - the half of the Beastmaster shape that damage tuning cannot buy.
///
/// Measured 2026-12-24 over six sessions (Combat Log TSV, which records the RECEIVER, unlike our
/// own damage hook): the dog lands 73.1 a bite but eats 21.55 a hit, and 8 hits across a whole day
/// took it to 53% of a 195 pool in one den pull. Two dogs carry 195 vitality, one carries 100 - a
/// 100 pool dies outright to the same pull. So the pet is not too weak and not ignored: its health
/// pool is the variable, and one value of it is a bug.
///
/// Three levers, all reversible through config:
///
///   1. HIDE (IncomingDamageMultiplier). A flat multiplier on damage a PET receives, applied in
///      Inheritance.IncomingPrefix so it works even when host armour is unreadable - which measured
///      true on 2026-12-24, and which silently skipped the armour path for whole sessions.
///   2. VITALITY FLOOR (VitalityFloor). Attribute 10 is Attribute_Vitality ("influences max
///      health"). Applied as an ADD modifier, never SetValue, so any buff already stacked on the
///      dog survives. Current health is rescaled by the same RATIO it had before, so the dog does
///      not get a free heal - it gets a bigger pool at the same percentage. The single exception is
///      a pet already at 0 health: that is a revive, not a rescale, so it is driven by
///      ReviveFraction and always logged with the word REVIVE.
///   3. PET THREAT (PetThreatScore). Attribute 18 is Attribute_ThreatScore and NO creature carries
///      it: dogs read 15, villagers 10, mobs 5 straight off their data sheets, so ThreatTuning's
///      MULTIPLY modifier can never bind. AttributeManager.AddAttribute can CREATE it, which is the
///      only route to a pet that actually pulls - the Beastmaster behaviour that has been missing.
///
/// The player is never touched: every path here requires the receiver to resolve to a Pet.
/// </summary>
internal static class PetSurvival
{
    internal const int VitalityAttrId = 10;      // Attribute_Vitality
    internal const int ThreatAttrId = 18;        // Attribute_ThreatScore
    internal const int HealthVarAttrId = 2200;   // VariableAttribute_Health
    internal const int ProficiencyAttrId = 316;  // Proficiency_DogCombat

    private static readonly HashSet<IntPtr> Done = new();
    private static bool _failNoted;

    internal static void TryApply(Pet pet)
    {
        if (pet == null) return;

        IntPtr key;
        try { key = pet.Pointer; } catch { return; }
        if (key == IntPtr.Zero || Done.Contains(key)) return;

        AttributeManager am;
        try { am = Inheritance.ManagerFor(pet); } catch { return; }
        if (am == null) return;                  // attributes not built yet - driver retries

        Done.Add(key);

        try
        {
            ApplyVitalityFloor(pet, am);
            ApplyPetThreat(pet, am);
        }
        catch (Exception e)
        {
            if (_failNoted) return;
            _failNoted = true;
            Plugin.L.LogWarning($"[survive] {Name(pet)}: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Raises a pet's health pool to the floor, keeping its current health percentage.</summary>
    private static void ApplyVitalityFloor(Pet pet, AttributeManager am)
    {
        float floor = Cfg.PetVitalityFloor.Value;
        if (floor <= 0f) return;

        int id = VitalityAttrId;
        bool has;
        try { has = am.HasAttribute(ref id); } catch { return; }
        if (!has)
        {
            Plugin.L.LogInfo($"[survive] {Name(pet)} has no attribute {VitalityAttrId} - " +
                             "vitality floor cannot apply to it.");
            return;
        }

        var vit = am.GetAttribute(VitalityAttrId);
        if (vit == null) return;

        float before = SafeValue(vit);
        if (before < 0f || before >= floor) return;

        // Read health BEFORE the floor and derive the ratio only from that reading. The previous
        // version fell back to the POST-floor ratio when pre-floor health was zero, and that ratio
        // is always 1.0 - so a downed dog was resurrected to a full pool and logged as "100%",
        // which is precisely the confusion this block claimed to have fixed. Measured 2026-12-26
        // in a Winter invasion: "health 0->195 of 195 (100%)" on a dog that entered at zero.
        float ratio = 1f;
        float healthBefore = ReadHealth(am, out float healthMax);
        bool maxKnown = healthBefore > 0f && healthMax > 0f;
        if (maxKnown) ratio = Mathf.Clamp01(healthBefore / healthMax);

        vit.AddModifier(new AttributeModifier(floor - before, ModifierOperation.ADD));

        float after = SafeValue(vit);
        ReadHealth(am, out float healthMaxAfter);

        // Three cases, and the log names which one ran - never a bare percentage that could mean
        // two different things:
        //   wounded/full -> the same percentage on a bigger pool (no free heal)
        //   downed (0)   -> ReviveFraction policy, labelled REVIVE so it is never read as a heal
        //   unreadable   -> health left exactly as it was; we do not guess a value
        string healed;
        if (healthBefore <= 0f)
        {
            float frac = Mathf.Clamp01(Cfg.PetReviveFraction.Value);
            if (frac <= 0f)
                healed = $"downed at 0 health, ReviveFraction 0 - left downed (pool {healthMaxAfter:0.#})";
            else if (healthMaxAfter <= 0f)
                healed = "downed at 0 health, pool unreadable - left downed";
            else
            {
                float target = healthMaxAfter * frac;
                try
                {
                    SetHealth(am, target);
                    healed = $"REVIVE downed pet {healthBefore:0.#}->{target:0.#} of {healthMaxAfter:0.#} " +
                             $"({frac * 100f:0}% of pool - policy, not a heal)";
                }
                catch (Exception e) { healed = $"REVIVE failed: {e.GetType().Name}"; }
            }
        }
        else if (!maxKnown)
        {
            healed = $"health unreadable (read {healthBefore:0.#} of {healthMax:0.#}) - left alone, no guess";
        }
        else if (healthMaxAfter <= 0f)
        {
            healed = $"pool unreadable after floor (was {healthMax:0.#}) - health left alone";
        }
        else
        {
            float target = healthMaxAfter * ratio;
            try
            {
                SetHealth(am, target);
                healed = $"health {healthBefore:0.#}->{target:0.#} of {healthMaxAfter:0.#} ({ratio * 100f:0}%)";
            }
            catch (Exception e) { healed = $"health set failed: {e.GetType().Name}"; }
        }

        Plugin.L.LogInfo($"[survive] {Stamp(pet, am)} vitality floor {floor:0}: " +
                         $"{before:0.#} -> {after:0.#}, {healed}");
    }

    /// <summary>
    /// Creates Attribute_ThreatScore on a pet when the game never gave it one. Additive by
    /// construction: nothing is overwritten, and 0 disables.
    /// </summary>
    private static void ApplyPetThreat(Pet pet, AttributeManager am)
    {
        float want = Cfg.PetThreatScore.Value;
        if (want <= 0f) return;

        int id = ThreatAttrId;
        bool has;
        try { has = am.HasAttribute(ref id); } catch { return; }

        float before = SafeF(() => pet.ThreatScore);

        if (has)
        {
            // Some other mod (or a future game build) already provides one - do not double up.
            Plugin.L.LogInfo($"[survive] {Stamp(pet, am)} already carries attribute {ThreatAttrId} " +
                             $"(ThreatScore {before:0.##}) - pet threat left alone.");
            return;
        }

        bool added;
        try { added = am.AddAttribute(ThreatAttrId, new SssAttribute(want)); }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"[survive] cannot add attribute {ThreatAttrId} to {Name(pet)}: " +
                                $"{e.GetType().Name}: {e.Message}");
            return;
        }

        float after = SafeF(() => pet.ThreatScore);
        Plugin.L.LogInfo($"[survive] {Name(pet)} pet threat: addAttribute({ThreatAttrId}) = {added}, " +
                         $"value {want:0.#}, ThreatScore {before:0.##} -> {after:0.##}" +
                         (Math.Abs(after - before) < 0.01f
                             ? " (UNCHANGED - native targeting is not reading the attribute; aggro still unsolved)"
                             : " (native targeting now reads it)"));
    }

    // ---- health helpers ----------------------------------------------------------------

    internal static float ReadHealth(AttributeManager am, out float max)
    {
        max = -1f;
        float cur = -1f;
        try
        {
            int id = HealthVarAttrId;
            if (am.HasVariableAttribute(ref id))
            {
                var h = am.GetVariableAttribute(ref id);
                if (h != null)
                {
                    cur = h.GetValue();
                    // No GetUpperBound on VariableAttribute: the upper bound is derived from
                    // vitality, so recover it from the normalised value instead (cur / n = max).
                    try
                    {
                        float n = h.GetNormalizedValue();
                        if (n > 0.0001f && cur > 0f) max = cur / n;
                    }
                    catch { }
                }
            }
        }
        catch { }
        if (max < 0f)
        {
            try { max = SafeValue(am.GetAttribute(VitalityAttrId)); } catch { }
        }
        return cur;
    }

    private static void SetHealth(AttributeManager am, float value)
    {
        int id = HealthVarAttrId;
        if (!am.HasVariableAttribute(ref id)) return;
        var h = am.GetVariableAttribute(ref id);
        if (h == null) return;
        h.SetValue(value);
    }

    private static float SafeValue(SssAttribute a)
    {
        try { return a == null ? -1f : a.GetValue(); } catch { return -1f; }
    }

    private static float SafeF(Func<float> f)
    {
        try { return f(); } catch { return -1f; }
    }

    /// <summary>
    /// Identity for the log. Three dogs all read "Dog(Clone)" as a Unity object name, which cost a
    /// whole session of inference when Aelith asked which dog had fought - every dog carries its own
    /// name, so use it: Creature.GetName() (the display name), then _customName, then _nameId.
    /// </summary>
    internal static string Label(Pet pet)
    {
        if (pet == null) return "pet";
        try
        {
            string n = pet.GetName();
            if (!string.IsNullOrWhiteSpace(n)) return n.Trim();
        }
        catch { }
        try
        {
            string c = pet._customName;
            if (!string.IsNullOrWhiteSpace(c)) return c.Trim();
        }
        catch { }
        try { return $"#{pet._nameId}"; } catch { }
        try { return pet.name; } catch { }
        return "pet";
    }

    /// <summary>Short identity stamp: name, pointer, and the DogCombat proficiency that drives output.</summary>
    internal static string Stamp(Pet pet, AttributeManager am)
    {
        string prof = "?";
        try
        {
            int id = ProficiencyAttrId;
            if (am != null && am.HasAttribute(ref id)) prof = am.GetAttribute(id).GetValue().ToString("0.##");
        }
        catch { }
        string ptr = "?";
        try { ptr = pet.Pointer.ToString("X6"); } catch { }
        return $"{Label(pet)} [{ptr} prof {prof}]";
    }

    private static string Name(Pet pet) => Label(pet);

    /// <summary>Forgets per-pet state so a re-spawned dog is handled again.</summary>
    internal static void Reset() => Done.Clear();
}
