using System;
using SSSGame;
using UnityEngine;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Makes the dog worth the kibble.
///
/// Moveset_DogCombatLeveling versus any player weapon, straight out of the asset:
///
///   field                              dog          sword / club
///   levelingPath.expertiseCap           25           100
///   expertiseGainMultiplier              1.0           1.6
///   attributeWeights[]                   0.01          0.33 x3 (sword), 0.66+0.33 (club)
///   expertiseCapMultiplierCurve     0.35 -> 2.0    1.0 -> 4.02
///
/// Four separate nerfs stacked on one animal: it learns slower, caps at a quarter of the
/// expertise, gains 1% damage per proficiency point where a sword gains 33%, and starts its
/// damage curve at a 65% penalty it never fully climbs out of. That is not "pets are a side
/// activity", that is a companion designed to fall off a cliff around the iron age.
///
/// This rewrites the loaded asset in memory. Nothing on disk changes, and every lever is a
/// config value set to -1 to leave vanilla alone.
/// </summary>
internal static class PetScaling
{
    private const string DogMovesetName = "Moveset_DogCombatLeveling";

    internal static bool Done { get; private set; }

    /// <returns>true once the dog moveset has been found and rewritten</returns>
    internal static bool TryApply()
    {
        if (Done) return true;
        if (!Cfg.ApplyDogScaling.Value) { Done = true; return true; }

        InteractionMoveset dog = null;
        try
        {
            var all = Resources.FindObjectsOfTypeAll<InteractionMoveset>();
            if (all == null) return false;
            foreach (var m in all)
            {
                if (m == null) continue;
                string n;
                try { n = m.name; } catch { continue; }
                if (n == DogMovesetName) { dog = m; break; }
            }
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"[scale] asset scan failed: {e.GetType().Name}: {e.Message}");
            Done = true;
            return true;
        }

        if (dog == null) return false;   // assets not loaded yet - caller retries

        try
        {
            var notes = new System.Collections.Generic.List<string>(4);

            var path = dog.levelingPath;
            if (path != null)
            {
                if (Cfg.DogExpertiseCap.Value >= 0f &&
                    Math.Abs(path.expertiseCap - Cfg.DogExpertiseCap.Value) > 0.01f)
                {
                    notes.Add($"expertiseCap {path.expertiseCap:0.#}->{Cfg.DogExpertiseCap.Value:0.#}");
                    path.expertiseCap = Cfg.DogExpertiseCap.Value;
                }
            }

            if (Cfg.DogExpertiseGain.Value >= 0f &&
                Math.Abs(dog.expertiseGainMultiplier - Cfg.DogExpertiseGain.Value) > 0.001f)
            {
                notes.Add($"gainMult {dog.expertiseGainMultiplier:0.##}->{Cfg.DogExpertiseGain.Value:0.##}");
                dog.expertiseGainMultiplier = Cfg.DogExpertiseGain.Value;
            }

            float weight = Cfg.DogDamageWeight.Value;
            if (weight >= 0f)
            {
                var weights = dog.attributeWeights;
                if (weights != null && weights.Length > 0)
                {
                    float before = -1f;
                    for (int i = 0; i < weights.Length; i++)
                    {
                        var entry = weights[i];
                        if (entry == null) continue;
                        if (i == 0) { try { before = entry._value; } catch { } }
                        entry._value = weight;
                        weights[i] = entry;
                    }
                    notes.Add($"damageWeight {before:0.###}->{weight:0.###} (x{weights.Length})");
                }
            }

            // The dominant lever. Vanilla gives the dog baseUnarmedDamage 2.0 against a sword's
            // 12.5, so even at full expertise it lands a fraction of a player hit - which is why a
            // companion that could not kill one skeleton died to three.
            float baseDmg = Cfg.DogBaseUnarmed.Value;
            if (baseDmg >= 0f && Math.Abs(dog.baseUnarmedDamage - baseDmg) > 0.01f)
            {
                notes.Add($"baseUnarmedDamage {dog.baseUnarmedDamage:0.##}->{baseDmg:0.##}");
                dog.baseUnarmedDamage = baseDmg;
            }

            float curveScale = Cfg.DogCapCurveScale.Value;
            if (curveScale > 0f && Math.Abs(curveScale - 1f) > 0.001f)
            {
                var curve = dog.expertiseCapMultiplierCurve;
                if (curve != null && curve.length > 0)
                {
                    var keys = curve.keys;
                    for (int i = 0; i < keys.Length; i++)
                    {
                        var k = keys[i];
                        k.value *= curveScale;
                        keys[i] = k;
                    }
                    curve.keys = keys;
                    notes.Add($"capCurve x{curveScale:0.##}");
                }
            }

            if (notes.Count > 0)
                Plugin.L.LogInfo($"[scale] {DogMovesetName}: {string.Join(", ", notes)}");
            else
                Plugin.L.LogInfo($"[scale] {DogMovesetName} already matches config - nothing to do.");
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"[scale] rewrite failed: {e.GetType().Name}: {e.Message}");
        }

        Done = true;
        return true;
    }
}

/// <summary>
/// Assets from sharedassets bundles load lazily, so we retry for the first 90 seconds instead of
/// guessing a delay. Gives up loudly rather than silently doing nothing.
/// </summary>
public class ScalingDriver : MonoBehaviour
{
    public ScalingDriver(IntPtr ptr) : base(ptr) { }

    private float _nextCheck;
    private float _deadline;

    private void Start()
    {
        _deadline = Time.unscaledTime + 90f;
    }

    private void Update()
    {
        if (PetScaling.Done) { enabled = false; return; }
        float now = Time.unscaledTime;
        if (now < _nextCheck) return;
        _nextCheck = now + 2f;

        if (PetScaling.TryApply()) { enabled = false; return; }

        if (now > _deadline)
        {
            Plugin.L.LogWarning($"[scale] {nameof(PetScaling)}: dog moveset not found after 90s - " +
                                "scaling left at vanilla. Check the log for the asset scan result.");
            enabled = false;
        }
    }
}
