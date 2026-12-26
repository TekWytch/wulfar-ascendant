using System;
using System.Collections.Generic;
using System.Text;
using SSSGame;
using SSSGame.Combat;
using SandSailorStudio.Attributes;
using UnityEngine;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Read-only targeting + survival probe (0.3.2). Two questions, answered with numbers:
///
/// 1. WHY nothing targets a dog. 0.3.1 overturned the first answer: attribute 18
///    (Attribute_ThreatScore) is absent on EVERY creature - dogs report ThreatScore 15, villagers 10,
///    mobs 5, all with attribute 18 absent - so threat is not stored there and a multiplier on it is
///    a permanent no-op.
/// 2. WHAT is actually hitting the dog. The damage hook has only ever seen damage a pet DEALS; the
///    receiver reads null, so [pettaken] has never fired once. Rather than guess at the hook, dump the
///    pet's live attribute table and report every attribute that DROPS between ticks. Whichever id
///    drops is health, and the delta is the damage taken - measured, not inferred.
///
/// Nothing here mutates game state.
/// </summary>
internal static class TargetProbe
{
    private const float Radius = 40f;
    private const float Interval = 6f;

    private static readonly Dictionary<int, Dictionary<int, float>> LastBase =
        new Dictionary<int, Dictionary<int, float>>();
    private static readonly Dictionary<int, Dictionary<int, float>> LastVar =
        new Dictionary<int, Dictionary<int, float>>();

    private static float _next;
    private static bool _failNoted;
    private static bool _attrNoted;

    internal static void Tick()
    {
        if (!Cfg.EnableTargetProbe.Value) return;

        float now = Time.unscaledTime;
        if (now < _next) return;

        try
        {
            var pets = UnityEngine.Object.FindObjectsOfType<Pet>();
            if (pets == null || pets.Length == 0) return;

            var mobs = UnityEngine.Object.FindObjectsOfType<Creature>();
            if (mobs == null) return;

            var engaged = new List<Creature>();
            for (int i = 0; i < mobs.Length; i++)
            {
                var m = mobs[i];
                if (m == null || m is Pet) continue;
                if (!NearAnyPet(m.transform.position, pets)) continue;
                // AttackTarget returns the creature itself for passives, so it is useless as an
                // "is this fighting" test. ThreatScore separates them cleanly: deer/den logic 0,
                // skeletons 5. Only things that can actually hurt the dog count.
                if (SafeF(() => m.ThreatScore) <= 0.01f) continue;
                engaged.Add(m);
            }

            _next = now + Interval;
            if (engaged.Count == 0) return;      // stay quiet unless something is actually fighting

            // ---- pets: full attribute table + everything that dropped since the last tick ----
            foreach (var p in pets)
            {
                if (p == null) continue;
                int id = Id(p);
                var baseAttrs = ReadAttrs(p, false);
                var varAttrs = ReadAttrs(p, true);

                Plugin.L.LogInfo($"[hpa] pet#{id} threat={SafeF(() => p.ThreatScore):0.##} " +
                                 $"mobs={engaged.Count} d={NearestEngaged(p.transform.position, engaged):0.#}m " +
                                 $"base=[{Describe(baseAttrs)}] var=[{Describe(varAttrs)}]");

                string lostB = Diff(LastBase, id, baseAttrs);
                string lostV = Diff(LastVar, id, varAttrs);
                if (lostB.Length > 0) Plugin.L.LogWarning($"[hpa] pet#{id} LOST base {lostB}");
                if (lostV.Length > 0) Plugin.L.LogWarning($"[hpa] pet#{id} LOST var {lostV}");
            }

            // ---- who the mobs are actually fighting ---------------------------------------
            foreach (var m in engaged)
            {
                Plugin.L.LogInfo($"[tgt] mob {m.name} threat={SafeF(() => m.ThreatScore):0.##} " +
                                 $"owner={Name(Safe(() => m._ownerTarget))} " +
                                 $"attack={Name(Safe(() => m.AttackTarget))} " +
                                 $"ctx={Name(Safe(() => m.TargetContext))} " +
                                 $"d={Dist(m.transform.position, pets):0.#}m");
            }

            // ---- the scores the dog has to beat -------------------------------------------
            try
            {
                var chars = UnityEngine.Object.FindObjectsOfType<Character>();
                if (chars != null)
                {
                    foreach (var ch in chars)
                    {
                        if (ch == null || !NearAnyPet(ch.transform.position, pets)) continue;
                        Plugin.L.LogInfo($"[tgt] char {ch.name} threat={SafeF(() => ch.ThreatScore):0.##} " +
                                         $"untargettable={SafeB(() => ch.untargettable)} " +
                                         $"d={Dist(ch.transform.position, pets):0.#}m");
                    }
                }
            }
            catch (Exception e) { Plugin.L.LogWarning("[tgt] char sweep: " + e.GetType().Name); }
        }
        catch (Exception e)
        {
            if (_failNoted) return;
            _failNoted = true;
            Plugin.L.LogWarning($"[tgt] probe failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// The pet's attribute table, straight off the manager. Base attributes are static per creature
    /// (measured: identical on all 78 samples); the variable table is the live one that ticks, which
    /// is where current health has to be.
    /// </summary>
    private static Dictionary<int, float> ReadAttrs(Component c, bool variable)
    {
        var result = new Dictionary<int, float>();
        try
        {
            var am = Inheritance.ManagerFor(c);
            if (am == null) return result;

            if (variable)
            {
                var vd = am._variableAttributes;
                if (vd != null)
                {
                    var ve = vd.GetEnumerator();
                    while (ve.MoveNext())
                    {
                        var kv = ve.Current;
                        try { if (kv.Value != null) result[kv.Key] = kv.Value.GetValue(); } catch { }
                    }
                }
                return result;
            }

            var dict = am._attributes;         // interop exposes the backing field as a property
            if (dict == null) return result;

            var e = dict.GetEnumerator();
            while (e.MoveNext())
            {
                var kv = e.Current;
                try { if (kv.Value != null) result[kv.Key] = kv.Value.GetValue(); } catch { }
            }
        }
        catch (Exception e)
        {
            if (_attrNoted) return result;
            _attrNoted = true;
            Plugin.L.LogWarning($"[hpa] attribute dump failed: {e.GetType().Name}: {e.Message}");
        }
        return result;
    }

    private static string Describe(Dictionary<int, float> attrs)
    {
        if (attrs.Count == 0) return "empty";
        var keys = new List<int>(attrs.Keys);
        keys.Sort();
        var sb = new StringBuilder();
        foreach (var k in keys) sb.Append(k).Append('=').Append(attrs[k].ToString("0.##")).Append(' ');
        return sb.ToString().TrimEnd();
    }

    /// <summary>Anything that went DOWN since the previous tick - that is damage taken.</summary>
    private static string Diff(Dictionary<int, Dictionary<int, float>> cache, int petId,
                               Dictionary<int, float> now)
    {
        if (!cache.TryGetValue(petId, out var prev))
        {
            cache[petId] = new Dictionary<int, float>(now);
            return "";
        }

        var sb = new StringBuilder();
        foreach (var kv in now)
        {
            if (!prev.TryGetValue(kv.Key, out float was)) continue;
            float d = kv.Value - was;
            if (d < -0.01f) sb.Append($"[{kv.Key}: {was:0.##}->{kv.Value:0.##} {d:0.#}] ");
        }

        cache[petId] = new Dictionary<int, float>(now);
        return sb.ToString().TrimEnd();
    }

    private static bool NearAnyPet(Vector3 pos, Pet[] pets)
    {
        for (int i = 0; i < pets.Length; i++)
        {
            if (pets[i] == null) continue;
            if ((pets[i].transform.position - pos).sqrMagnitude <= Radius * Radius) return true;
        }
        return false;
    }

    private static float Dist(Vector3 pos, Pet[] pets)
    {
        float best = 9999f;
        for (int i = 0; i < pets.Length; i++)
        {
            if (pets[i] == null) continue;
            float d = Vector3.Distance(pets[i].transform.position, pos);
            if (d < best) best = d;
        }
        return best;
    }

    private static float NearestEngaged(Vector3 pos, List<Creature> mobs)
    {
        float best = 9999f;
        for (int i = 0; i < mobs.Count; i++)
        {
            if (mobs[i] == null) continue;
            float d = Vector3.Distance(mobs[i].transform.position, pos);
            if (d < best) best = d;
        }
        return best;
    }

    private static string Name(IAttackTarget t)
    {
        if (t == null) return "none";
        try { return t.transform != null ? t.transform.name : "noTransform"; }
        catch { return "err"; }
    }

    private static int Id(Component c)
    {
        try { return c.GetInstanceID(); } catch { return -1; }
    }

    private static T Safe<T>(Func<T> f) where T : class
    {
        try { return f(); } catch { return null; }
    }

    private static float SafeF(Func<float> f)
    {
        try { return f(); } catch { return -1f; }
    }

    private static bool SafeB(Func<bool> f)
    {
        try { return f(); } catch { return false; }
    }
}
