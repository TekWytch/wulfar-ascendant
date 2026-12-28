using System;
using System.Collections.Generic;
using SandSailorStudio.Storage;
using SSSGame;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Read-only. Answers the one question that blocks joining a combat log to a save snapshot:
/// what does a live Pet expose that also appears in the save?
///
/// Where the answer comes from - all read out of the decompile, none of it guessed:
///   Pet : Creature, IStorageSerializable            (SSSGame)
///   IStorageSerializable.Serialize(DataObject destination) -> DataObject
///   DataObject : DataElement, IEnumerable&lt;KeyValuePair&lt;string, DataElement&gt;&gt;   (public ctor)
///   DataElementInt / UInt / Float / Bool / String / DataArray / nested DataObject
/// Pet's own key constants: c_Player "player", c_VillagerHost "vId", c_StructureHost "sHost",
/// c_Stance "stnc", c_UniqueId "upid", c_UniqueName "upn".
///
/// "upid" is the one that matters: a unique pet id written by the game itself, so it is stable
/// across sessions and exists on both sides of the join. "stnc" (stance) is the id the save
/// snapshot showed at 2201, but a stance is a value, not an identity.
///
/// Two dead ends, recorded so they are not walked again:
///   1. `Creature.serializables` is EMPTY on live pets (three dumped, all zero) and
///      `_creatureSerializables` is never populated anywhere in the decompile. Neither is the
///      road to a pet's data - the pet itself is the IStorageSerializable.
///   2. System.Reflection over Il2Cpp objects only ever returns the wrapper's own fields
///      (`isWrapped`, `pooledPtr`), never the game's. Reflection cannot see through the interop
///      proxy, so the first version of this probe learned nothing. Typed access is the only way in.
///
/// Writes nothing. Off by default. Bounded to 10 pets, 240 lines each.
/// </summary>
internal static class PetIdentityProbe
{
    private static readonly HashSet<IntPtr> Done = new();
    private const int MaxPetsPerSession = 10;
    private const int MaxLinesPerPet = 240;
    private const int MaxArrayItems = 12;

    private static int _petsLeft = MaxPetsPerSession;
    private static int _linesLeft;

    // Keys the game writes, most useful first.
    private static readonly string[] KeysOfInterest = { "upid", "upn", "stnc", "vId", "sHost", "player" };

    internal static void TryDump(Pet pet)
    {
        try
        {
            if (Cfg.ProbePetIdentity == null || !Cfg.ProbePetIdentity.Value) return;
            if (pet == null || _petsLeft <= 0 || _linesLeft < 0) return;

            IntPtr key;
            try { key = pet.Pointer; } catch { return; }
            if (key == IntPtr.Zero || Done.Contains(key)) return;
            Done.Add(key);
            _petsLeft--;
            _linesLeft = MaxLinesPerPet;

            Dump(pet);
        }
        catch (Exception e)
        {
            Emit($"failed for one pet: {e.GetType().Name}: {e.Message}");
        }
    }

    private static void Dump(Pet pet)
    {
        Emit($"--- pet '{PetName(pet)}' ptr={pet.Pointer.ToInt64():X} ---");

        // The save stores sHost as a world position per pet record, and the kennel/den dogs hold
        // their spot, so position is the dependable join: it exists on both sides and does not
        // depend on getting the save's key alignment exactly right.
        try
        {
            var p = pet.transform.position;
            Emit($"  pos = {p.x:F2}, {p.y:F2}, {p.z:F2}");
        }
        catch (Exception e) { Emit($"  pos: unavailable ({e.GetType().Name})"); }

        IStorageSerializable storage;
        try { storage = pet.TryCast<IStorageSerializable>(); }
        catch (Exception e) { Emit($"TryCast<IStorageSerializable> threw: {e.GetType().Name}"); return; }

        if (storage == null)
        {
            Emit("pet is not an IStorageSerializable - nothing to read");
            return;
        }

        var dest = new DataObject();
        DataObject data = null;
        try { data = storage.Serialize(dest); }
        catch (Exception e) { Emit($"Serialize threw: {e.GetType().Name}: {e.Message}"); }
        if (data == null)
        {
            Emit("Serialize returned null - reading whatever landed in the destination instead");
            data = dest;
        }

        // The join keys first, by name. This part cannot fail even if enumeration will not.
        foreach (string k in KeysOfInterest)
        {
            DataElement el;
            try
            {
                if (!data.TryGetElement(k, out el)) { Emit($"  {k} = <absent>"); continue; }
            }
            catch (Exception e) { Emit($"  {k}: TryGetElement threw {e.GetType().Name}"); continue; }
            Emit($"  {k} = {Describe(el)}");
        }

        // Then every other key the game wrote, so the next question does not need another build.
        try
        {
            int n = 0;
            foreach (var kv in Entries(data))
            {
                if (_linesLeft <= 0) break;
                string k = kv.Key;
                if (Array.IndexOf(KeysOfInterest, k) >= 0) continue;
                Emit($"  {k} = {Describe(kv.Value)}");
                n++;
            }
            Emit($"  ({n} further keys)");
        }
        catch (Exception e)
        {
            Emit($"  enumeration failed ({e.GetType().Name}) - named keys above are still valid");
        }
    }

    /// <summary>
    /// Every spawned dog is `Dog(Clone)` in Unity, so gameObject.name makes three pets
    /// indistinguishable. Resolve the real name the same way the damage logs do:
    /// Creature.GetName(), then Pet._customName, then Pet._nameId.
    /// </summary>
    private static string PetName(Pet pet)
    {
        try { string n = pet.GetName(); if (!string.IsNullOrEmpty(n)) return n; }
        catch { }
        try { string c = pet._customName; if (!string.IsNullOrEmpty(c)) return c; }
        catch { }
        try { return "nameId=" + pet._nameId; }
        catch { }
        try { return pet.name; }
        catch { return "?"; }
    }

    /// <summary>
    /// DataObject's own enumerator cannot drive a C# foreach (Il2CppSystem's generic IEnumerator
    /// exposes no MoveNext to the compiler), so read the private Dictionary it wraps. The concrete
    /// Dictionary enumerator does work - the interface is what does not.
    /// </summary>
    private static List<KeyValuePair<string, DataElement>> Entries(DataObject obj)
    {
        var list = new List<KeyValuePair<string, DataElement>>();
        try
        {
            var dict = obj._elements;
            if (dict == null) return list;
            foreach (var kv in dict)
            {
                if (list.Count >= MaxLinesPerPet) break;
                list.Add(new KeyValuePair<string, DataElement>(kv.Key, kv.Value));
            }
        }
        catch { }
        return list;
    }

    /// <summary>Typed read of a DataElement; unknown subclasses fall back to their type name.</summary>
    private static string Describe(DataElement el)
    {
        if (el == null) return "null";

        try
        {
            var i = el.TryCast<DataElementInt>();    if (i != null) return i.value.ToString();
            var u = el.TryCast<DataElementUInt>();   if (u != null) return u.value.ToString();
            var f = el.TryCast<DataElementFloat>();  if (f != null) return f.value.ToString();
            var b = el.TryCast<DataElementBool>();   if (b != null) return b.value.ToString();
            var s = el.TryCast<DataElementString>(); if (s != null) return "\"" + s.value + "\"";

            var obj = el.TryCast<DataObject>();
            if (obj != null) return "{object: " + Summarize(obj) + "}";

            var arr = el.TryCast<DataArray>();
            if (arr != null) return "{array: " + Summarize(arr) + "}";
        }
        catch (Exception e)
        {
            return $"<describe threw {e.GetType().Name}>";
        }

        string tn;
        try { tn = el.GetType().Name; } catch { tn = "?"; }
        // Some elements (sHost on live pets) are a bare DataElement holding a typed payload the
        // casts above miss. ToString is the only way to see inside them.
        try
        {
            string s = el.ToString();
            if (!string.IsNullOrEmpty(s) && s != tn) return $"<{tn}: {s}>";
        }
        catch { }
        return $"<{tn}>";
    }

    /// <summary>Nested objects and arrays, one level and capped - enough to recognise structure.</summary>
    private static string Summarize(DataObject obj)
    {
        var parts = new List<string>();
        foreach (var kv in Entries(obj))
        {
            if (parts.Count >= MaxArrayItems) { parts.Add("..."); break; }
            parts.Add(kv.Key + "=" + Describe(kv.Value));
        }
        return string.Join(", ", parts);
    }

    private static string Summarize(DataArray arr)
    {
        var parts = new List<string>();
        try
        {
            int count = arr.Count;
            for (int i = 0; i < count && i < MaxArrayItems; i++)
            {
                DataElement el;
                try { el = arr[i]; } catch { break; }
                parts.Add(Describe(el));
            }
            if (count > MaxArrayItems) parts.Add("..." + count + " total");
        }
        catch { return "<unreadable>"; }
        return string.Join(", ", parts);
    }

    private static void Emit(string line)
    {
        Plugin.L?.LogInfo("[petid] " + line);
    }
}
