using System;
using System.Collections.Generic;
using HarmonyLib;
using SSSGame;
using SSSGame.Combat;
using SandSailorStudio.Attributes;
using UnityEngine;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Stat inheritance, the WoW-beast-master shape: a companion is worth feeding when it grows with
/// its owner instead of alongside him. Two levers, both measured rather than guessed.
///
/// A. WEAPON DAMAGE (outgoing). ASKA weapons carry no attributes - `WeaponizedItemInfo.damageValues`
///    is a Vector2 on the item, and the equipped item is buried behind an inventory walk. Rather
///    than plumbing that, the player's OWN hit is observed in the damage pipeline: when the player
///    swings, `DamageData.baseDamage` IS the equipped weapon's damage for that swing (measured
///    2026-12-24: dog 5.00, player 17.9-25.3, same field). That number is cached, and a fraction of
///    it is added to every pet bite as a flat bonus. Self-calibrating, no equipment access, and it
///    cannot drift from reality because it is reality.
///
/// B. ARMOUR (incoming). `Attribute_Armor` (id 124) is a real stat that equipment grants - leather
///    boots 10, plate 60-80, so a full suit lands in the low hundreds. The pet inherits a fraction
///    of the host's armour and that becomes damage reduction applied HERE, in our own prefix,
///    rather than by writing the attribute onto the dog and hoping native mitigation honours it.
///    Deterministic: reduction = inherited / (inherited + K), capped. K is the single calibration
///    knob - raise it if the dog feels too tanky, lower it if armour stops mattering.
///
/// Neither lever touches the player: `ObservePlayerHit` is read-only, and the reduction path only
/// fires when the RECEIVER is a pet.
/// </summary>
internal static class Inheritance
{
    // Attribute ids, straight out of SandSailorStudio_Attributes_AttributeConfig.json.
    // Do not "tidy" these into enums - the game looks them up by int.
    internal const int ArmorAttrId = 124;
    internal const int DefencePointsAttrId = 146;

    /// <summary>Damage of the player's own last swing, however it could be read. 0 until they hit.</summary>
    private static float _lastSwingDamage;
    private static int _swingProbes;
    private static int _armorLogs;
    private static int _missLogs;

    // Same frame-scoped guard shape as PetDamage: an override that calls base delivers the same
    // DamageData twice in one frame, and pooled instances make a pointer-only key unsafe.
    private static readonly Dictionary<int, int> ReducedInFrame = new();

    internal static bool AnyEnabled =>
        Cfg.WeaponInheritEnabled.Value || Cfg.ArmorInheritEnabled.Value;

    // ---- A. weapon damage ------------------------------------------------------------------

    // One-shot diagnostics. When a lever looks inert the log has to name the thing that failed,
    // otherwise every test costs a relaunch and tells us nothing.
    private static readonly HashSet<string> _dealerTypes = new();
    private static int _recvProbes;

    /// <summary>
    /// Diagnostic, capped at a few distinct dealer types per session. `damageDealer` is an
    /// interface proxy whose runtime type is not a Component, so this is the only honest way to
    /// learn what the game hands the damage pipeline.
    /// </summary>
    internal static void ProbeDealer(DamageData d)
    {
        if (_dealerTypes.Count >= 3 || d == null) return;
        try
        {
            var dl = d.damageDealer;
            string t;
            try { t = dl == null ? "null" : dl.GetType().Name; } catch { t = "?"; }
            string key = t + "|" + PetDamage.Name(dl);
            if (!_dealerTypes.Add(key)) return;
            Plugin.L.LogInfo($"[inherit] dealer probe: type {t}, go {PetDamage.Name(dl)}, base {d.baseDamage:0.00}");
        }
        catch { }
    }

    /// <summary>
    /// Prefix on every TakeDamage(DamageData) entry point. Only acts when the RECEIVER is a pet,
    /// so player health, mob health and pet outgoing damage are all untouched here.
    /// The probe branch exists because pets taking damage was completely silent in the 0.2.0
    /// Draugr test: either the receiver resolution misses pets, or the prefix never sees a pet at
    /// all - and those need different fixes.
    /// </summary>
    internal static void IncomingPrefix(DamageData damage, object __instance)
    {
        if (damage == null || !Cfg.ArmorInheritEnabled.Value) return;

        // `damageReceiver` is null in practice: measured 2026-12-24, every probe line printed
        // "receiver null" through a whole Draugr fight, so the receiver field can never identify a
        // pet. The patched instance IS the thing taking the hit, so it is tried first.
        var recvGo = PetDamage.GoAny(__instance) ?? PetDamage.GoOf(damage.damageReceiver);

        Pet pet;
        try { pet = PetDamage.PetOf(recvGo); } catch { return; }
        if (pet == null)
        {
            if (_recvProbes < 3)
            {
                _recvProbes++;
                Plugin.L.LogInfo($"[inherit] incoming probe: instance {PetDamage.Name(__instance)}, " +
                                 $"receiver {PetDamage.Name(damage.damageReceiver)}, " +
                                 $"dealer {PetDamage.Name(damage.damageDealer)}, base {damage.baseDamage:0.00} - not a pet");
            }
            return;
        }

        try
        {
            if ((damage.damageFlags & DamageFlags.Healing) != 0) return;

            float mit = Mitigation(pet);

            // The hide multiplier is the survival lever that cannot be skipped by an unreadable
            // armour stat: measured 2026-12-24, HostArmor returned nothing for whole sessions and
            // the reduction path returned early every time.
            float hide = Cfg.PetIncomingMultiplier.Value;
            if (hide <= 0f) hide = 1f;

            if (mit <= 0.001f && Math.Abs(hide - 1f) < 0.001f)
            {
                if (_missLogs < Cfg.InheritLog.Value)
                {
                    _missLogs++;
                    float a = HostArmor(pet);
                    Plugin.L.LogInfo($"[inherit] {NameOf(pet)} took a hit with no armour reduction " +
                                     $"(host armour {(a < 0f ? "unreadable" : a.ToString("0"))}); " +
                                     $"check [Inheritance] ArmorInheritFraction.");
                }
                return;
            }

            int id = damage.GetHashCode();
            int frame = Time.frameCount;
            if (ReducedInFrame.TryGetValue(id, out var seen) && seen == frame) return;
            if (ReducedInFrame.Count > 256) ReducedInFrame.Clear();
            ReducedInFrame[id] = frame;

            float keep = (1f - mit) * hide;
            float b0 = damage.baseDamage, a0 = damage.attributeBonus, r0 = damage.result;
            bool touched = false;
            if (b0 > 0f) { damage.baseDamage = b0 * keep; touched = true; }
            if (a0 > 0f) { damage.attributeBonus = a0 * keep; touched = true; }
            if (r0 > 0f) { damage.result = r0 * keep; touched = true; }

            if (_armorLogs < Cfg.InheritLog.Value)
            {
                _armorLogs++;
                Plugin.L.LogInfo($"[inherit] {NameOf(pet)} -{((1f - keep) * 100f):0}% on incoming " +
                                 $"(armour -{(mit * 100f):0}%, hide x{hide:0.##}) " +
                                 $"(host armour {HostArmor(pet):0}, inherited " +
                                 $"{HostArmor(pet) * Cfg.ArmorInheritFraction.Value:0}, K " +
                                 $"{Cfg.ArmorMitigationK.Value:0}) base {b0:0.00}->{damage.baseDamage:0.00}" +
                                 (touched ? "" : ", nothing present to scale"));
            }
        }
        catch (Exception e)
        {
            if (_missLogs < Cfg.InheritLog.Value + 1)
            {
                _missLogs++;
                Plugin.L.LogWarning($"[inherit] reduction skipped: {e.GetType().Name}: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Read-only. Called for every damage event where the dealer is the player, so the measurement is
    /// warm by the time the dog swings. Three sources are tried in order, because the obvious one was
    /// measured empty: on a player swing `baseDamage` reads 0.00 (2026-12-24), which is why 0.2.1
    /// inherited nothing at all.
    ///   1. `DamageData.weapon` - the equipped WeaponizedItem, whose `WeaponInfo.damageValues` is the
    ///      item's own roll range. Item truth: no event field has to be populated for it to be right.
    ///   2. `result` - what the hit actually resolved to.
    ///   3. `baseDamage + attributeBonus` - last resort for a swing with no item.
    /// Whatever is chosen is printed once, with all the raw fields, so the next log proves the choice.
    /// </summary>
    internal static void ObservePlayerHit(DamageData d, GameObject receiver)
    {
        if (!Cfg.WeaponInheritEnabled.Value || d == null) return;
        try
        {
            if ((d.damageFlags & DamageFlags.Healing) != 0) return;

            float measured = 0f;
            string source = "nothing";
            string detail = "";

            try
            {
                var w = d.weapon;
                if (w != null)
                {
                    var info = w.WeaponInfo;
                    if (info != null)
                    {
                        var v = info.damageValues;
                        string item = "?";
                        try { item = info.name; } catch { }
                        detail = $" weapon={item}[{v.x:0.00}-{v.y:0.00}]";
                        if (v.y > 0.01f) { measured = (v.x + v.y) * 0.5f; source = "weapon range"; }
                    }
                    else detail = " weapon=<no info>";
                }
            }
            catch (Exception e) { detail = $" weapon=<{e.GetType().Name}>"; }

            if (measured <= 0.01f && d.result > 0.01f) { measured = d.result; source = "result"; }
            if (measured <= 0.01f)
            {
                float fb = d.baseDamage + d.attributeBonus;
                if (fb > 0.01f) { measured = fb; source = "base+bonus"; }
            }

            // A harvest action carries an equipped item but no damage at all (measured 2026-12-24: the
            // iron skinning knife overwrote a real 1.65 from a bone arrow with 2.55 while butchering).
            // A real hit always populates base, bonus or result, so all-zero means "not a hit".
            if (d.baseDamage <= 0.01f && d.attributeBonus <= 0.01f && d.result <= 0.01f)
            {
                if (_swingProbes < 3)
                {
                    _swingProbes++;
                    Plugin.L.LogInfo($"[inherit] skipped non-damaging action:{detail} " +
                                     $"(base 0, bonus 0, result 0, flags {d.damageFlags}) - measurement kept at {_lastSwingDamage:0.00}");
                }
                return;
            }

            if (measured <= 0.01f)
            {
                if (_swingProbes < 3)
                {
                    _swingProbes++;
                    Plugin.L.LogInfo($"[inherit] player hit measured nothing:{detail} " +
                                     $"base {d.baseDamage:0.00}, bonus {d.attributeBonus:0.00}, " +
                                     $"result {d.result:0.00}, flags {d.damageFlags}");
                }
                return;
            }

            bool moved = Math.Abs(measured - _lastSwingDamage) >= 0.005f;
            _lastSwingDamage = measured;
            if (moved && _swingProbes < Cfg.InheritLog.Value)
            {
                _swingProbes++;
                Plugin.L.LogInfo($"[inherit] player swing {measured:0.00} from {source}{detail} " +
                                 $"(base {d.baseDamage:0.00}, bonus {d.attributeBonus:0.00}, result {d.result:0.00}) " +
                                 $"-> dog flat bonus {FlatBonus():0.00} on {PetDamage.Describe(receiver)}");
            }
        }
        catch { }
    }

    /// <summary>Flat damage a pet bite gains from the owner's weapon. 0 when disabled or unmeasured.</summary>
    internal static float FlatBonus()
    {
        if (!Cfg.WeaponInheritEnabled.Value) return 0f;
        float w = _lastSwingDamage > 0f ? _lastSwingDamage : Cfg.WeaponFallbackDamage.Value;
        if (w <= 0f) return 0f;
        float bonus = w * Cfg.WeaponInheritFraction.Value;
        float cap = Cfg.WeaponInheritCap.Value;
        if (cap > 0f && bonus > cap) bonus = cap;
        return bonus > 0f ? bonus : 0f;
    }

    // ---- B. armour -------------------------------------------------------------------------

    /// <summary>Player character seen dealing damage - the fallback owner when `pet.host` is unusable.</summary>
    private static PlayerCharacter _player;

    /// <summary>The player character most recently seen dealing damage (or found on demand). Read-only
    /// accessor for the login probe; the inheritance code above is the only writer.</summary>
    internal static PlayerCharacter CachedPlayer => _player;

    internal static void NotePlayer(PlayerCharacter pc)
    {
        if (pc != null) _player = pc;
        else
        {
            try { if (_player == null) _player = UnityEngine.Object.FindObjectOfType<PlayerCharacter>(); }
            catch { }
        }
    }

    /// <summary>
    /// The manager the game itself would use. `AttributeManager` is not on the Creature's own object:
    /// it sits on a PARENT and is reached through the game's `GetAttributeManager()` extension (which
    /// resolves the parentAttributeManager proxy). Measured 2026-12-24: the previous
    /// self+children search reported "host armour unreadable" for two wolf bites on a pet that was
    /// resolved correctly, so the lookup path - not the id - was the fault. 124 = Attribute_Armor,
    /// confirmed against data/attribute-map.json.
    /// </summary>
    /// <summary>Read-only access to the attribute manager for the tuning modules.</summary>
    internal static AttributeManager ManagerFor(Component c) => ManagerOf(c);

    private static AttributeManager ManagerOf(Component c)
    {
        if (c == null) return null;

        // `GetAttributeManager()` / `Attributes` are members of Creature, not of Component, and
        // PlayerCharacter is not a Creature - it owns one. Resolve the Creature first, then ask it.
        Creature creature = null;
        try { creature = c as Creature; } catch { }
        if (creature == null) { try { creature = c.GetComponentInParent<Creature>(); } catch { } }
        if (creature == null) { try { creature = c.GetComponentInChildren<Creature>(true); } catch { } }

        if (creature != null)
        {
            try { var am = creature.GetAttributeManager(); if (am != null) return am; } catch { }
            try { var am2 = creature.Attributes; if (am2 != null) return am2; } catch { }
        }

        try { var am = c.GetComponentInParent<AttributeManager>(); if (am != null) return am; } catch { }
        try { var am = c.GetComponentInChildren<AttributeManager>(true); if (am != null) return am; } catch { }
        return null;
    }

    /// <summary>Host armour, or -1 when it cannot be read (no host, no manager, no attribute).</summary>
    internal static float HostArmor(Pet pet)
    {
        Creature host = null;
        try { host = pet != null ? pet.host : null; } catch { }

        float v = ArmorOf(host, "host");
        if (v >= 0f) return v;
        return ArmorOf(_player, "player");
    }

    private static float ArmorOf(Component c, string tag)
    {
        if (c == null) { DumpOnce(null, $"{tag}: nothing to read"); return -1f; }

        var am = ManagerOf(c);
        if (am == null) { DumpOnce(null, $"{tag}: no AttributeManager on {PetDamage.Describe(c)}"); return -1f; }

        int id = ArmorAttrId;
        bool has = false;
        try { has = am.HasAttribute(ref id); } catch { }
        DumpOnce(am, $"{tag} {PetDamage.Describe(c)}: id {id} present={has}");
        if (!has) return -1f;

        try { var a = am.GetAttribute(id); return a != null ? a.GetValue() : -1f; }
        catch { return -1f; }
    }

    private static bool _dumped;

    /// <summary>
    /// One-shot: list the attributes this manager actually holds, with their real names. Guessing ids
    /// from asset json is how a correct id ends up looking like a broken one; this prints the truth.
    /// </summary>
    private static void DumpOnce(AttributeManager am, string why)
    {
        if (_dumped) return;
        _dumped = true;

        var sb = new System.Text.StringBuilder();
        sb.Append("[inherit] attribute dump - ").Append(why);

        if (am != null)
        {
            int n = 0;
            try
            {
                var dict = am._attributes;
                if (dict != null)
                {
                    sb.Append($"; {dict.Count} entries");
                    foreach (var kv in dict)
                    {
                        if (n++ >= 24) { sb.Append(", ..."); break; }
                        int id = kv.Key;
                        string nm = "?";
                        try { nm = Property.NameToString(ref id); } catch { }
                        float val = -1f;
                        try { val = kv.Value != null ? kv.Value.GetValue() : -1f; } catch { }
                        sb.Append($"\n    {id} {nm} = {val:0.##}");
                    }
                }
                else sb.Append("; no attribute dictionary");
            }
            catch (Exception e) { sb.Append($"; dump failed {e.GetType().Name}: {e.Message}"); }
        }

        Plugin.L.LogInfo(sb.ToString());
    }

    /// <summary>Fraction of incoming pet damage to remove, 0..cap.</summary>
    internal static float Mitigation(Pet pet)
    {
        if (!Cfg.ArmorInheritEnabled.Value) return 0f;
        float armor = HostArmor(pet);
        if (armor <= 0f) return 0f;

        float inherited = armor * Cfg.ArmorInheritFraction.Value;
        float k = Cfg.ArmorMitigationK.Value;
        if (k < 1f) k = 1f;
        float mit = inherited / (inherited + k);

        float cap = Cfg.ArmorMitigationCap.Value;
        if (cap > 0f && mit > cap) mit = cap;
        return mit < 0f ? 0f : mit;
    }

    private static string NameOf(Component c)
    {
        // "Dog(Clone)" identifies nothing: every spawned dog shares that Unity object name. Pets carry
        // their own name, so attribution goes through it and a damage line can be traced to one animal.
        try
        {
            if (c is Pet p) return PetSurvival.Label(p);
        }
        catch { }
        try { return c != null && c.gameObject != null ? c.gameObject.name : "pet"; }
        catch { return "pet"; }
    }
}
