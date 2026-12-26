using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using SSSGame;
using SSSGame.Combat;
using UnityEngine;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Scales damage a pet deals, at the damage event itself.
///
/// Why here and not at the moveset asset: the 2026-12-24 wolf-den measurement (combat log TSV)
/// showed a dog landing 5.00 a bite and 6.00 on the heavy, result == (baseDamage + attributeBonus)
/// x damageMultiplier with attributeBonus pinned at 0, and zero variance across six hits. The
/// in-memory rewrite of Moveset_DogCombatLeveling had set baseUnarmedDamage 2 -> 8 and predicted
/// ~5.6. Observing exactly 5.00 means the runtime Dog(Clone) is not reading that asset field - the
/// asset is either copied per prefab or the value is captured elsewhere at spawn - and because
/// attributeBonus stays 0, the expertise/weight half of the rewrite contributes nothing either.
///
/// DamageData.damageDealer is reachable and mutable at TakeDamage time (the combat log reads the
/// same object every hit), so the multiplier is placed on the value that is demonstrably the one
/// the game applies - independent of which upstream field produced it.
///
/// Scaled: baseDamage, attributeBonus and result, all by the same factor, so a receiver that
/// recomputes from the parts and one that applies result directly both land on the same number.
/// </summary>
internal static class PetDamage
{
    private static readonly Dictionary<int, int> ScaledInFrame = new();
    private static int _logged;
    private static int _takenLogged;

    private sealed class Tally
    {
        public string Name = "pet";
        public int Hits;
        public float Total, Min, Max;
    }

    private static readonly Dictionary<IntPtr, Tally> _tallyOf = new();
    private static readonly HashSet<long> _tallySeen = new();
    private static int _post;
    private static bool _scalingOn;

    internal static void Install(Harmony harmony)
    {
        float factor = Cfg.PetDamageMultiplier.Value;
        bool doScale = Cfg.ApplyPetDamage.Value && factor > 1.001f;
        _scalingOn = doScale;

        // The outgoing hook is also the read-only observer for weapon inheritance, so it stays
        // installed whenever either inheritance lever is on, even with scaling disabled.
        if (!doScale && !Inheritance.AnyEnabled)
        {
            Plugin.L.LogInfo($"[petdmg] off (enabled={Cfg.ApplyPetDamage.Value}, x{factor:0.##}, " +
                             $"inheritance off).");
            return;
        }
        if (!doScale)
            Plugin.L.LogInfo($"[petdmg] outgoing multiplier off; hook installed for inheritance only.");

        var mi = typeof(PetDamage).GetMethod(nameof(Prefix),
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        if (mi == null)
            throw new MissingMethodException($"{nameof(PetDamage)}.{nameof(Prefix)} not found - cannot hook");
        var prefix = new HarmonyMethod(mi) { priority = Priority.First };

        // Diagnostic postfix: reads the same DamageData *after* the game has filled result, so one
        // wisp fight shows both halves of the computation. Pure logging - it never mutates. Off when
        // PetDamageLog = 0.
        HarmonyMethod postfix = null;
        if (Cfg.PetDamageLog.Value > 0)
        {
            var pmi = typeof(PetDamage).GetMethod(nameof(Postfix),
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (pmi != null) postfix = new HarmonyMethod(pmi) { priority = Priority.Last };
        }

        // Same enumeration the combat log uses: overrides hide the base method, so every type that
        // *declares* TakeDamage(DamageData) is patched rather than Character alone.
        // B. armour inheritance rides a second prefix on the same entry points, but only ever acts
        // when the RECEIVER is a pet. Installed only while the feature is on.
        HarmonyMethod incPrefix = null;
        if (Cfg.ArmorInheritEnabled.Value)
        {
            var imi = typeof(Inheritance).GetMethod(nameof(Inheritance.IncomingPrefix),
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (imi != null) incPrefix = new HarmonyMethod(imi) { priority = Priority.First };
        }

        int patched = 0, skipped = 0;
        foreach (var t in typeof(Character).Assembly.GetTypes())
        {
            if (t.IsInterface || t.IsAbstract) continue;
            MethodInfo target = null;
            try
            {
                target = t.GetMethod("TakeDamage",
                    BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Instance | BindingFlags.DeclaredOnly,
                    null, new[] { typeof(DamageData) }, null);
            }
            catch { }
            if (target == null || target.IsAbstract) continue;

            try { harmony.Patch(target, prefix: prefix, postfix: postfix); patched++; }
            catch { skipped++; }

            if (incPrefix != null)
            {
                try { harmony.Patch(target, prefix: incPrefix); }
                catch { }
            }
        }

        if (patched == 0)
            Plugin.L.LogError("[petdmg] no TakeDamage(DamageData) entry points found - pet damage " +
                              "scaling is INERT this session. Report this; the assembly layout changed.");
        Plugin.L.LogInfo($"[petdmg] pet damage x{factor:0.##} on {patched} damage entry points " +
                         $"({skipped} skipped). Applied to damage a pet DEALS" +
                         (Cfg.ArmorInheritEnabled.Value
                             ? "; damage a pet TAKES is reduced by inherited armour."
                             : "; damage a pet or the player TAKES is never touched."));
    }

    internal static void Prefix(DamageData damage, object __instance)
    {
        if (damage == null) return;

        Pet pet;
        try { pet = PetOf(damage.damageDealer); } catch { return; }
        if (pet == null)
        {
            // Not a pet swinging. If it is the player, this hit is the only trustworthy read on the
            // equipped weapon's damage - cache it for the inheritance bonus (read-only).
            try
            {
                if (Inheritance.AnyEnabled)
                {
                    Inheritance.ProbeDealer(damage);
                    if (IsPlayerDealer(damage.damageDealer))
                    {
                        Inheritance.NotePlayer(PlayerOf(damage.damageDealer) ?? PlayerOf(GoAny(__instance)));
                        Inheritance.ObservePlayerHit(damage,
                            GoAny(__instance) ?? GoOf(damage.damageReceiver));
                    }
                }
            }
            catch { }
            return;
        }

        try
        {
            if ((damage.damageFlags & DamageFlags.Healing) != 0) return;

            // Harvesting is not combat. Measured 2026-12-24: the dog skinning a carcass arrives here as
            // damage flagged IgnoreHarvestTool|Harvest and got scaled 10.00 -> 25.00, i.e. a butcher's
            // interaction inherited a combat multiplier it was never balanced for. Skip the whole
            // harvest family so a carcass cannot be over-damaged by a bite bonus.
            if ((damage.damageFlags & (DamageFlags.Harvest | DamageFlags.IgnoreHarvestTool)) != 0) return;

            // Never inflate what a pet takes, and never inflate friendly fire onto the player.
            var receiver = GoAny(__instance) ?? GoOf(damage.damageReceiver);
            if (receiver != null)
            {
                var hitPet = receiver.GetComponentInParent<Pet>();
                if (hitPet != null)
                {
                    // Read-only, and deliberately before the return: this path was invisible, so a
                    // whole wulfar fight logged the dog dealing 65 damage and not one hit taken.
                    // That cannot be told apart from a bug that makes pets immune, which is exactly
                    // the wrong thing to leave unmeasured while training is being added.
                    if (_takenLogged < Cfg.PetDamageLog.Value)
                    {
                        _takenLogged++;
                        string pn = "pet";
                        try { pn = hitPet.gameObject != null ? hitPet.gameObject.name : "pet"; } catch { }
                        string from = "?";
                        try { from = Name(damage.damageDealer); } catch { }
                        float vit = float.NaN;
                        try
                        {
                            var am = Inheritance.ManagerFor(hitPet);
                            if (am != null && am._attributes != null &&
                                am._attributes.TryGetValue(10, out var va) && va != null)
                                vit = va.GetValue();
                        }
                        catch { }
                        Plugin.L.LogInfo($"[pettaken] {from} -> {pn} " +
                                         $"base {damage.baseDamage:0.00}, bonus {damage.attributeBonus:0.00}, " +
                                         $"result {damage.result:0.00}, mult {damage.damageMultiplier:0.00}, " +
                                         $"vitality {vit:0.#}, flags {damage.damageFlags}");
                    }
                    return;
                }
                if (receiver.GetComponentInParent<PlayerCharacter>() != null) return;
            }

            // v0.1.5: NO gate on damage.result. Measured 2026-12-24 on live wisp fights - at prefix
            // time result is still 0 and the game computes it inside TakeDamage. The v0.1.4 guard
            // `result <= 0` therefore skipped every single hit, which is why the TSV kept showing
            // base 5.00 after the multiplier was proven installed.
            float b0 = damage.baseDamage, a0 = damage.attributeBonus;
            float r0 = damage.result, m0 = damage.damageMultiplier;

            // An override that calls base delivers the same DamageData twice in one frame. Pooled
            // instances make a pointer-only guard unsafe across frames, so the guard is frame-scoped.
            int id = damage.GetHashCode();
            int frame = Time.frameCount;
            if (ScaledInFrame.TryGetValue(id, out var seen) && seen == frame) return;
            if (ScaledInFrame.Count > 256) ScaledInFrame.Clear();
            ScaledInFrame[id] = frame;

            float factor = _scalingOn ? Cfg.PetDamageMultiplier.Value : 1f;

            // A. weapon inheritance: a flat bonus derived from the owner's measured swing, added on
            // top of the multiplier. Added to baseDamage only - the game recomputes result from
            // base+bonus inside TakeDamage (measured: result is 0 at prefix time), so putting it in
            // one place is what keeps it from being counted twice. If base was empty but result was
            // already set, the bonus rides result instead.
            float flat = 0f;
            try { flat = Inheritance.FlatBonus(); } catch { }

            bool touched = false;
            float nb = b0 > 0f ? b0 * factor + flat : 0f;
            if (nb > 0f) { damage.baseDamage = nb; touched = true; }
            if (a0 > 0f) { damage.attributeBonus = a0 * factor; touched = true; }
            if (r0 > 0f) { damage.result = r0 * factor + (b0 > 0f ? 0f : flat); touched = true; }

            if (_logged < Cfg.PetDamageLog.Value)
            {
                _logged++;
                string who = "pet";
                try { who = pet.gameObject != null ? pet.gameObject.name : "pet"; } catch { }
                if (!touched)
                    Plugin.L.LogInfo($"[petdmg] {who}[{StanceOf(pet)}] -> {Describe(receiver)} nothing to scale: " +
                                     $"base {b0:0.00}, bonus {a0:0.00}, result {r0:0.00}, mult {m0:0.00}");
                else
                    Plugin.L.LogInfo($"[petdmg] {who}[{StanceOf(pet)}] x{factor:0.##} +{flat:0.00} weapon " +
                                     $"-> {Describe(receiver)} " +
                                     $"on base {b0:0.00}->{damage.baseDamage:0.00}, " +
                                     $"bonus {a0:0.00}->{damage.attributeBonus:0.00}, " +
                                     $"result {r0:0.00}->{damage.result:0.00}, mult {m0:0.00}");
            }
        }
        catch (Exception e)
        {
            // A throwing prefix would break the damage call itself. Fail open, once.
            if (_logged < Cfg.PetDamageLog.Value + 1)
            {
                _logged++;
                Plugin.L.LogWarning($"[petdmg] scaling skipped: {e.GetType().Name}: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Diagnostic only: reads DamageData after TakeDamage returned, so result/attributeBonus are
    /// whatever the game computed. Paired with the prefix line this identifies the formula in one
    /// wisp fight: post.base/base tells you whether the game honoured the input we moved.
    /// </summary>
    internal static void Postfix(DamageData damage)
    {
        if (damage == null) return;

        // Counted first and unconditionally: this is the tuning instrument. Gating the count on the
        // log budget made the numbers disappear exactly during the fights worth tuning - a Haugr
        // fight logged 2 hits while the game's own combat log recorded 8 worth 863.8 damage.
        try { Count(damage); } catch { }

        if (_post >= Cfg.PetDamageLog.Value) return;
        try
        {
            if (PetOf(damage.damageDealer) == null) return;
            _post++;
            Plugin.L.LogInfo($"[petdmg] after[{StanceOf(PetOf(damage.damageDealer))}]: base {damage.baseDamage:0.00}, " +
                             $"bonus {damage.attributeBonus:0.00}, mult {damage.damageMultiplier:0.00}, " +
                             $"result {damage.result:0.00}, flags {damage.damageFlags}");
        }
        catch { }
    }

    /// <summary>
    /// Running per-dog damage tally. Final damage only: the postfix runs after TakeDamage, so
    /// `result` is the number the game actually applied. Harvest and healing are excluded - a dog
    /// skinning a carcass would otherwise inflate the combat average by a factor of ten.
    /// </summary>
    private static void Count(DamageData d)
    {
        if ((d.damageFlags & (DamageFlags.Harvest | DamageFlags.IgnoreHarvestTool | DamageFlags.Healing)) != 0) return;
        if (d.result <= 0f) return;

        var pet = PetOf(d.damageDealer);
        if (pet == null) return;

        // Pooled DamageData delivers the same instance twice in one frame; count it once.
        long key = ((long)Time.frameCount << 32) ^ (uint)d.GetHashCode();
        if (_tallySeen.Count > 512) _tallySeen.Clear();
        if (!_tallySeen.Add(key)) return;

        IntPtr pk;
        try { pk = pet.Pointer; } catch { return; }

        if (!_tallyOf.TryGetValue(pk, out var t))
        {
            t = new Tally();
            try { t.Name = pet.gameObject != null ? pet.gameObject.name : "pet"; } catch { }
            _tallyOf[pk] = t;
        }

        float v = d.result;
        t.Hits++;
        t.Total += v;
        if (v > t.Max) t.Max = v;
        if (t.Min <= 0f || v < t.Min) t.Min = v;

        int every = Cfg.TallyEvery.Value;
        if (every > 0 && t.Hits % every == 0)
            Plugin.L.LogInfo($"[tally] {t.Name}: hits={t.Hits} total={t.Total:0.0} " +
                             $"avg={t.Total / t.Hits:0.00} min={t.Min:0.00} max={t.Max:0.00}");
    }

    /// <summary>Every tally so far, for the audit dump. Empty string when nothing has hit yet.</summary>
    internal static string DumpTallies()
    {
        if (_tallyOf.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var kv in _tallyOf)
        {
            var t = kv.Value;
            sb.Append($"\n    {t.Name}: hits={t.Hits} total={t.Total:0.0} " +
                      $"avg={(t.Hits > 0 ? t.Total / t.Hits : 0f):0.00} min={t.Min:0.00} max={t.Max:0.00}");
        }
        return sb.ToString();
    }

    /// <summary>
    /// Diagnostic only. Stance is snapshotted by `PetCombatQuest._startedStance` when combat begins, so a
    /// hit stamped Defensive may still be resolving under the stance in effect at fight start - which is
    /// exactly why a stance change mid-fight looks inert.
    /// </summary>
    private static string StanceOf(Pet p)
    {
        try { return p != null ? p.CurrentStance.ToString() : "?"; } catch { return "?"; }
    }

    private static string NameOf(object o)
    {
        if (o == null) return "null";
        try
        {
            var go = GoOf(o);
            if (go != null && !string.IsNullOrEmpty(go.name)) return go.name;
        }
        catch { }
        try
        {
            if (o is Component c && c.gameObject != null) return c.gameObject.name;
        }
        catch { }
        // Some receivers implement IDamageReceiver without exposing a usable gameObject
        // (the wisp logged as "?"), so fall back to the IL2CPP type name - enough to tell
        // wisp from wolf from player in a log.
        try { return o.GetType().Name; } catch { return "?"; }
    }

    /// <summary>
    /// Name plus runtime type, for log lines about an object that may be a bare `GameObject`, an
    /// interface proxy, or an `__instance` whose own object has the generic name "GameObject".
    /// A generic root name identifies nothing, so the nearest named parent is included.
    /// </summary>
    internal static string Describe(object o)
    {
        if (o == null) return "null";
        string tn = "?";
        try { tn = o.GetType().Name; } catch { }
        var go = GoAny(o);
        if (go == null) return tn;
        string n = "";
        try { n = go.name ?? ""; } catch { }
        if (string.IsNullOrEmpty(n) || n == "GameObject")
        {
            try
            {
                var tr = go.transform;
                var par = tr != null ? tr.parent : null;
                if (par != null && !string.IsNullOrEmpty(par.name)) return $"{tn}:{par.name}/{n}";
            }
            catch { }
        }
        return string.IsNullOrEmpty(n) ? tn : $"{tn}:{n}";
    }

    internal static Pet PetOf(object o)
    {
        var go = GoAny(o);
        return go == null ? null : go.GetComponentInParent<Pet>();
    }

    /// <summary>
    /// True when the damage came from a player. `damageDealer` is an interface proxy, not the
    /// PlayerCharacter component, so `damageDealer is PlayerCharacter` quietly returns false —
    /// measured 2026-12-24: across a whole Draugr fight the inheritance observer never fired once,
    /// and every pet bite logged "+0.00 weapon". Resolve through the gameObject and search the
    /// hierarchy, exactly the path PetOf() takes for pets.
    /// </summary>
    internal static bool IsPlayerDealer(object o)
    {
        if (o == null) return false;
        try { if (o is PlayerCharacter) return true; } catch { }
        var go = GoOf(o);
        if (go == null) return false;
        try { if (go.GetComponentInParent<PlayerCharacter>() != null) return true; } catch { }
        try { if (go.GetComponentInChildren<PlayerCharacter>(true) != null) return true; } catch { }
        return false;
    }

    /// <summary>
    /// The PlayerCharacter component behind a dealer, by the same three paths IsPlayerDealer() tries.
    /// Cached by the inheritance reader so armour can be read even when `pet.host` is unusable.
    /// </summary>
    internal static PlayerCharacter PlayerOf(object o)
    {
        if (o == null) return null;
        try { if (o is PlayerCharacter pc) return pc; } catch { }
        var go = GoAny(o);
        if (go == null) return null;
        try { var pc = go.GetComponentInParent<PlayerCharacter>(); if (pc != null) return pc; } catch { }
        try { return go.GetComponentInChildren<PlayerCharacter>(true); } catch { }
        return null;
    }

    internal static string Name(object o) => NameOf(o);

    /// <summary>
    /// Game object for a receiver/dealer OR for a Harmony __instance. `damageReceiver` is null in
    /// practice (measured 2026-12-24), so the patched instance itself is usually the only source.
    /// </summary>
    internal static GameObject GoAny(object o)
    {
        if (o is GameObject g) return g;
        if (o is Component c) { try { return c.gameObject; } catch { return null; } }
        return GoOf(o);
    }

    /// <summary>Both sides are interface proxies, so neither casts to Component directly.</summary>
    internal static GameObject GoOf(object o)
    {
        if (o is IDamageDealer dl) { try { return dl.gameObject; } catch { return null; } }
        if (o is IDamageReceiver dr) { try { return dr.gameObject; } catch { return null; } }
        return null;
    }
}
