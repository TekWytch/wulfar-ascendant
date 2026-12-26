using System;
using System.Collections.Generic;
using System.Text;
using Il2CppInterop.Runtime;
using SSSGame;
using SandSailorStudio.Attributes;
using SandSailorStudio.Inventory;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Read-only reconnaissance for the kennel pillars (training, growth, breeding).
///
/// Deliberately dumb: it walks the objects that already exist and prints what it finds. Every section
/// is wrapped separately, because a single unreadable field must not take the whole dump down - a
/// partial answer that says which part failed is worth more than silence. It writes nothing to the
/// game state and spawns nothing.
///
/// Triggers, in order of usefulness:
///  1. State changes, sampled every half second: a dog appearing, a trough feed (hunger rises), a pup
///     maturing (normalised age moves), any stat moving, the worker count changing. This is the one
///     that matters - waiting for a keypress means waiting for Aelith to remember, and it already
///     failed once because the hotkey path is not reliable on this install.
///  2. The audit key, for a manual full pass.
/// </summary>
public class KennelAudit : MonoBehaviour
{
    public KennelAudit(IntPtr ptr) : base(ptr) { }

    private const int IdVitality = 10;
    private const int IdStrength = 11;
    private const int IdHunger = 101;
    private const int IdDogCombat = 316;

    private struct Snap
    {
        public float Vitality, Strength, Hunger, Combat, Age;
        public bool Valid;
    }

    private static bool _autoDone;
    private static bool _keyDiagDone;
    private static int _runs;
    private static float _lastDump;
    private static float _nextPupReport;
    private static int _penBoxes = -1;
    private static readonly Dictionary<IntPtr, Snap> _seen = new();
    private static readonly List<string> _pending = new();

    private float _nextScan;
    private float _nextWatch;
    private float _nextKeyCheck;

    private void Update()
    {
        if (!Cfg.AuditEnabled.Value) return;

        float now = Time.unscaledTime;

        // Auto pass: wait until there is actually something to describe.
        if (!_autoDone && now >= _nextScan)
        {
            _nextScan = now + 3f;
            try
            {
                if (FindObjectsOfType<Kennel>() is { Length: > 0 } &&
                    FindObjectsOfType<Pet>() is { Length: > 0 })
                {
                    _autoDone = true;
                    Dump("auto");
                }
            }
            catch { }
        }

        if (now >= _nextWatch)
        {
            _nextWatch = now + 0.5f;
            Watch();
        }

        // While any dog is immature, say where it is every twenty seconds. A pup that exists in the
        // pet list but cannot be seen is either inside geometry or somewhere it should not be, and
        // only a coordinate can tell those apart.
        if (now >= _nextPupReport)
        {
            _nextPupReport = now + 20f;
            PupReport();
        }

        if (now < _nextKeyCheck) return;
        _nextKeyCheck = now + 0.05f;

        // The hotkey has gone silent on this install before, and a silent hotkey looks exactly like
        // "nothing to report". Log what the keyboard actually sends so the configured key can be
        // corrected instead of guessed at.
        try
        {
            var anyKb = Keyboard.current;
            if (anyKb != null && anyKb.anyKey.wasPressedThisFrame)
            {
                var pressedNames = new StringBuilder();
                foreach (var c in anyKb.allKeys)
                    if (c.wasPressedThisFrame) pressedNames.Append(c.keyCode).Append(' ');
                string names = pressedNames.ToString().Trim();
                if (names.Length > 0)
                    Plugin.L.LogInfo($"[audit] key seen: {names} (audit key configured: {Cfg.AuditKey.Value})");
            }
        }
        catch { }

        if (!_keyDiagDone)
        {
            _keyDiagDone = true;
            try
            {
                Plugin.L.LogInfo($"[audit] hotkey probe: key={Cfg.AuditKey.Value}, " +
                                 $"Keyboard.current={(Keyboard.current == null ? "null" : "present")}");
            }
            catch (Exception e)
            {
                Plugin.L.LogInfo($"[audit] hotkey probe failed: {e.GetType().Name}");
            }
        }

        if (KeyPressed(Cfg.AuditKey.Value))
            Dump($"key x{++_runs}");
    }

    // ------------------------------------------------------------- change watch

    /// <summary>
    /// Sample the dogs and the kennel and dump when anything actually moved. Feeding, taming and
    /// maturing are what we need to see, and each of them changes exactly one of these numbers.
    /// </summary>
    private static void Watch()
    {
        try
        {
            var pets = FindObjectsOfType<Pet>();
            if (pets == null) return;

            if (pets.Length != _seen.Count)
                _pending.Add($"dogs {_seen.Count}->{pets.Length}");

            var live = new HashSet<IntPtr>();

            foreach (var p in pets)
            {
                if (p == null) continue;
                IntPtr key = p.Pointer;
                live.Add(key);

                var s = Sample(p);
                if (!s.Valid) continue;

                if (!_seen.TryGetValue(key, out var old))
                {
                    _seen[key] = s;
                    string coat = "";
                    try { coat = $", coat {p.Color:0.00}"; } catch { }
                    _pending.Add("new dog sampled" + coat);
                    continue;
                }

                if (s.Hunger > old.Hunger + 0.01f) _pending.Add("fed (hunger up)");
                if (Mathf.Abs(s.Age - old.Age) > 0.02f) _pending.Add($"age {old.Age:0.##}->{s.Age:0.##}");
                if (Mathf.Abs(s.Vitality - old.Vitality) > 0.01f) _pending.Add($"vitality {old.Vitality:0.#}->{s.Vitality:0.#}");
                if (Mathf.Abs(s.Strength - old.Strength) > 0.01f) _pending.Add($"strength {old.Strength:0.#}->{s.Strength:0.#}");
                if (Mathf.Abs(s.Combat - old.Combat) > 0.01f) _pending.Add($"dogcombat {old.Combat:0.#}->{s.Combat:0.#}");

                _seen[key] = s;
            }

            // Drop entries for dogs that despawned, otherwise a dead dog pins the count forever.
            if (live.Count != _seen.Count)
            {
                var dead = new List<IntPtr>();
                foreach (var k in _seen.Keys) if (!live.Contains(k)) dead.Add(k);
                foreach (var k in dead) _seen.Remove(k);
            }

            // The pen changes without any dog changing: a box queued in it is the difference between
            // "a pup is coming" and "a pup is stuck", so its count belongs in the change line.
            int penBoxes = CountBoxesInPens();
            if (_penBoxes < 0) _penBoxes = penBoxes;
            else if (penBoxes != _penBoxes)
            {
                _pending.Add($"pen boxes {_penBoxes}->{penBoxes}");
                _penBoxes = penBoxes;
            }

            if (_pending.Count == 0) return;

            float now = Time.unscaledTime;
            if (now - _lastDump < 2f) return;   // coalesce bursts (a feed touches several values)

            string why = string.Join("; ", _pending);
            _pending.Clear();

            // A change is news; a sixty-line audit is not. The watch used to call Dump() on every
            // tick of a dog's age, which is how a console fills with telemetry nobody asked for.
            // Changes are now a single line, and the full dump belongs to the hotkey.
            _lastDump = Time.unscaledTime;
            if (Cfg.AuditChangeAlerts.Value)
                Plugin.L.LogMessage($"[audit] change: {why}");
        }
        catch { }
    }

    private static Snap Sample(Pet p)
    {
        var s = new Snap();
        try
        {
            var am = Inheritance.ManagerFor(p);
            if (am == null) return s;
            s.Vitality = ReadAttr(am, IdVitality);
            s.Strength = ReadAttr(am, IdStrength);
            s.Hunger = ReadAttr(am, IdHunger);
            s.Combat = ReadAttr(am, IdDogCombat);
            s.Age = p.NormalizedAge;
            s.Valid = true;
        }
        catch { }
        return s;
    }

    private static float ReadAttr(AttributeManager am, int id)
    {
        try
        {
            var dict = am._attributes;
            if (dict != null && dict.TryGetValue(id, out var a) && a != null) return a.GetValue();
        }
        catch { }
        return float.NaN;
    }

    /// <summary>
    /// Read the key through the new Input System first, legacy second. Legacy Input.GetKeyDown throws
    /// on this game's input setup rather than returning false, so a legacy-only hotkey is dead for the
    /// whole session; and F1-F11 are already claimed by other mods, which is why the default is the
    /// backquote. Both enums share key names, so one config string drives both paths.
    /// </summary>
    private static bool KeyPressed(KeyCode code)
    {
        try
        {
            var kb = Keyboard.current;
            if (kb != null && Enum.TryParse<Key>(code.ToString(), true, out var key))
                return kb[key].wasPressedThisFrame;
        }
        catch { }

        try { return Input.GetKeyDown(code); } catch { return false; }
    }

    // ------------------------------------------------------------------- dump

    private static void Dump(string why)
    {
        _lastDump = Time.unscaledTime;

        var sb = new StringBuilder();
        sb.Append($"[audit] kennel/dog reconnaissance ({why})");

        Section(sb, "KENNEL", () =>
        {
            var kennels = FindObjectsOfType<Kennel>();
            if (kennels == null || kennels.Length == 0) { sb.Append("\n  none found"); return; }
            foreach (var k in kennels)
            {
                if (k == null) continue;
                sb.Append($"\n  {NameOf(k)}");
                sb.Append($"\n    dog boxes: {DescribeContainer(k.dogBoxContainerComponent)}");
                sb.Append($"\n    dog box items: {DescribeBoxItems(k.dogBoxContainerComponent)}");
                sb.Append($"\n    food: {DescribeContainer(k.foodContainerComponent)}");
                sb.Append($"\n    releasePetsWhenFullyGrown: {k.releasePetsWhenFullyGrown}");
                sb.Append($"\n    premiseMaxDistance: {k.premiseMaxDistance:0.##}");
                sb.Append($"\n    worker capacity: {k.startingWorkerCapacity}");
                sb.Append($"\n    assigned villagers: {DescribeWorkers(k)}");
                sb.Append($"\n    tameable creature configs: {DescribeTameables(k)}");
            }
        });

        Section(sb, "BREEDING GATE", () =>
        {
            sb.Append(BreedingDriver.StatusText());
        });

        Section(sb, "DOGS", () =>
        {
            var pets = FindObjectsOfType<Pet>();
            if (pets == null || pets.Length == 0) { sb.Append("\n  none found"); return; }
            sb.Append($"\n  {pets.Length} pet(s) alive");
            foreach (var p in pets)
            {
                if (p == null) continue;
                sb.Append($"\n  {NameOf(p)}");
                sb.Append($"\n    id: {SafeStr(() => p.UniquePetId.ToString())}" +
                          $", mature: {SafeStr(() => p.IsMature.ToString())}" +
                          $", kennel: {SafeStr(() => p.KennelId.ToString())}");
                sb.Append($"\n    assigned: {SafeStr(() => HostStatus(p))}"); 
                sb.Append($"\n    sheet: {SafeStr(() => SheetName(p))}");
                sb.Append($"\n    age: normalized {SafeStr(() => p.NormalizedAge.ToString("0.###"))}" +
                          $", age attr {SafeStr(() => p._ageVAttr != null ? p._ageVAttr.GetValue().ToString("0.###") : "null")}");
                sb.Append($"\n    serializables: {SafeStr(() => p._creatureSerializables == null ? "null" : p._creatureSerializables.Count.ToString())}");
                sb.Append($"\n    perks: {SafeStr(() => DescribePerks(p))}");
                sb.Append($"\n    attributes: {DescribeAttributes(p)}");
            }
        });

        Section(sb, "DAMAGE TALLY", () =>
        {
            var tallies = PetDamage.DumpTallies();
            sb.Append(string.IsNullOrEmpty(tallies) ? "\n  no pet damage recorded yet" : tallies);
        });

        // Message level, not Info: the console is configured to hide Info so other mods cannot flood
        // it, and the audit the player deliberately asked for must survive that filter.
        Plugin.L.LogMessage(sb.ToString());
    }

    // ---------------------------------------------------------------- helpers

    private static void Section(StringBuilder sb, string name, Action body)
    {
        sb.Append($"\n{name}:");
        try { body(); }
        catch (Exception e) { sb.Append($"\n  !! {name} section failed: {e.GetType().Name}: {e.Message}"); }
    }

    private static string SafeStr(Func<string> f)
    {
        try { return f(); } catch (Exception e) { return $"<{e.GetType().Name}>"; }
    }

    private static string NameOf(Component c)
    {
        try { return c.gameObject != null ? c.gameObject.name : "(unnamed)"; }
        catch { return "(unnamed)"; }
    }

    /// <summary>
    /// Does a dog still know its kennel once it has been released? Breeding is gated on "assigned to
    /// this kennel", but adults leave the pen (releasePetsWhenFullyGrown), so the gate is only
    /// expressible if the link survives. Logs all three signals separately: _inKennel (currently
    /// housed), TryGetHostKennel (resolvable right now) and KennelId (the networked id, logged above),
    /// because a released dog can fail the first two and still keep the third.
    /// </summary>
    private static string HostStatus(Pet p)
    {
        string inKennel = SafeStr(() => p._inKennel.ToString());
        string host;
        try
        {
            host = p.TryGetHostKennel(out var k) && k != null ? NameOf(k) : "none";
        }
        catch (Exception e) { host = "ERR " + e.GetType().Name; }
        return $"inKennel={inKennel} host={host}";
    }

    /// <summary>
    /// PetDataSheet inherits CreatureDataSheet, so the display name is on the base.
    /// Kept out of the interpolation hole because a ternary there breaks string parsing.
    /// </summary>
    private static string SheetName(Pet p)
    {
        var sheet = p.GetPetDataSheet();
        return sheet != null ? sheet.localizedName : "null";
    }

    // ------------------------------------------------------------------ pup whereabouts

    private static int CountBoxes(ItemContainerComponent c)
    {
        if (c == null) return 0;
        try
        {
            var box = c.container;
            if (box == null) return 0;
            var items = new Il2CppSystem.Collections.Generic.List<Item>();
            box.GetItemsToList(items);
            return items.Count;
        }
        catch { return 0; }
    }

    private static int CountBoxesInPens()
    {
        int total = 0;
        try
        {
            var kennels = FindObjectsOfType<Kennel>();
            if (kennels == null) return 0;
            foreach (var k in kennels)
                if (k != null) total += CountBoxes(k.dogBoxContainerComponent);
        }
        catch { }
        return total;
    }

    /// <summary>
    /// Every immature dog, with the only numbers that separate "a pup you cannot see" from "a pup
    /// that is not there": world position, distance to its host kennel, and its normalised age.
    /// </summary>
    private static void PupReport()
    {
        try
        {
            var pets = FindObjectsOfType<Pet>();
            if (pets == null || pets.Length == 0) return;

            int pups = 0;
            foreach (var p in pets)
            {
                if (p == null) continue;
                bool mature = true;
                try { mature = p.IsMature; } catch { }
                if (mature) continue;
                pups++;

                string pos = "?", host = "?", age = "?";
                try
                {
                    var v = p.transform.position;
                    pos = $"({v.x:0.#}, {v.y:0.#}, {v.z:0.#})";
                    age = p.NormalizedAge.ToString("0.###");
                    if (p.TryGetHostPosition(out var h))
                        host = $"{Vector3.Distance(v, h):0.#}m from host";
                }
                catch { }

                string coat = "?";
                try { coat = p.Color.ToString("0.00"); } catch { }
                string kenn = "?";
                try { kenn = p.KennelId.ToString(); } catch { }

                Plugin.L.LogInfo($"[audit] pup: {SafeStr(() => NameOf(p))} age {age} coat {coat} "
                                 + $"kennel {kenn} at {pos}, {host}");
            }

            if (pups > 0)
                Plugin.L.LogInfo($"[audit] pups: {pups} immature dog(s) in world; "
                                 + $"pen box container holds {CountBoxesInPens()} box(es)");
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"[audit] pup report failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// One line per dog box sitting in a container. This is the breeding-probe payload: sex and
    /// maturity live on the box ITEM (Kennel.IsFemale / IsMature / GetNormColorFromItem), not on the
    /// live Pet - SSSGame.Pet carries no sex field at all, so nothing can pair two dogs by sex while
    /// they are walking around. If these flags read sensibly on a real box, a pup can be authored as
    /// a cloned box flagged immature and handed to the kennel, which spawns and saves it natively.
    /// Enumerate the container's OWN inventory only: the predicate overload of GetItemsList reached
    /// into neighbouring containers and once reported the trough's raw meat as if it were in a box.
    /// </summary>
    private static string DescribeBoxItems(ItemContainerComponent c)
    {
        if (c == null) return "null";
        return SafeStr(() =>
        {
            var box = c.container;
            if (box == null) return "no ItemContainer";

            // box.Inventory is an ItemCollection - the kennel's whole set of containers - so the old
            // GetItemsList(items, _ => true) call on it walked every container in the kennel and
            // reported the food trough's raw meat as if it sat in the dog box. Ask the box itself.
            var items = new Il2CppSystem.Collections.Generic.List<Item>();
            int count = -1;
            try { count = box.GetItemsToList(items); } catch { }
            if (items.Count == 0) return "none";

            int declared = -1;
            try { declared = box.GetItemCount(); } catch { }
            string note = (declared >= 0 && declared != items.Count)
                ? $"  [container reports {declared} item(s)]"
                : "";

            var sb = new StringBuilder();
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null) { sb.Append("\n      (null item)"); continue; }
                string name = SafeStr(() => it.info != null ? it.info.GetName() : "?");
                string mature = SafeStr(() => Kennel.IsMature(it).ToString());
                string female = SafeStr(() => Kennel.IsFemale(it).ToString());
                string color = SafeStr(() => Kennel.GetNormColorFromItem(it).ToString("0.###"));
                sb.Append($"\n      {name}  mature={mature} female={female} color={color}");
            }
            return sb.ToString() + note;
        });
    }

    /// <summary>
    /// Used and free slots for a container. Total is the real capacity, which is the question the
    /// kennel cap comes down to: dog boxes are items here, so the cap is whatever this holds.
    /// </summary>
    private static string DescribeContainer(ItemContainerComponent c)
    {
        if (c == null) return "null";
        return SafeStr(() =>
        {
            var go = c.gameObject != null ? c.gameObject.name : "?";
            var box = c.container;
            if (box == null) return $"{go} (no ItemContainer)";

            int items = -1, empty = -1, used = -1;
            string canAdd = "?";
            try { items = box.GetItemCount(); } catch { }
            try { empty = box.GetEmptySlots(); } catch { }
            try { used = box.GetAllUsedSlotsCount(); } catch { }
            try { canAdd = box.canAddItems.ToString(); } catch { }

            return $"{go}: {items} item(s), {used} used slot(s), {empty} free slot(s) => capacity {items + empty}, canAddItems={canAdd}";
        });
    }

    private static string DescribeWorkers(Kennel k)
    {
        return SafeStr(() =>
        {
            var list = k.GetAssignedVillagers();
            if (list == null) return "null list";
            var names = new StringBuilder();
            int n = 0;
            foreach (var a in list)
            {
                if (n++ > 0) names.Append(", ");
                names.Append(a == null ? "<null>" : a.GetType().Name);
            }
            return $"{list.Count} [{names}]";
        });
    }

    private static string DescribeTameables(Kennel k)
    {
        return SafeStr(() =>
        {
            var list = k.tameableCreatures;
            if (list == null) return "null";
            return $"{list.Count}";
        });
    }

    /// <summary>Perk names on the dog, if the manager exposes them - this decides if training rides perks.</summary>
    private static string DescribePerks(Pet p)
    {
        var pm = p.perksManager;
        if (pm == null) return "null";
        var sb = new StringBuilder();
        int n = 0;
        try
        {
            string type = SafeStr(() => pm.PerkType.ToString());
            int count = -1;
            try { count = pm.AppliedPerksCount; } catch { }
            sb.Append($"type={type}, AppliedPerksCount={count}");

            var perks = pm._appliedPerks;
            if (perks == null) return sb.Append(", no applied list").ToString();
            sb.Append($", {perks.Count} [");
            foreach (var perk in perks)
            {
                if (n++ > 0) sb.Append(", ");
                sb.Append(perk == null ? "<null>" : SafeStr(() => perk.ToString()));
            }
            return sb.Append("]").ToString();
        }
        catch (Exception e)
        {
            return $"manager present, unreadable ({e.GetType().Name})";
        }
    }

    private static string DescribeAttributes(Pet p)
    {
        return SafeStr(() =>
        {
            var am = Inheritance.ManagerFor(p);
            if (am == null) return "no attribute manager";
            var dict = am._attributes;
            if (dict == null) return "no attribute dictionary";

            var sb = new StringBuilder();
            sb.Append($"{dict.Count} entries");
            int n = 0;
            foreach (var kv in dict)
            {
                if (n++ >= 28) { sb.Append(", ..."); break; }
                int id = kv.Key;
                string nm = "?";
                try { nm = Property.NameToString(ref id); } catch { }
                float val = -1f;
                try { val = kv.Value != null ? kv.Value.GetValue() : -1f; } catch { }
                sb.Append($"\n      {id} {nm} = {val:0.###}");
            }
            return sb.ToString();
        });
    }
}
