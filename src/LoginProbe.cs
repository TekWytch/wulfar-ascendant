using System;
using Il2CppInterop.Runtime.Injection;
using SSSGame;
using UnityEngine;

namespace Aelith.WulfarAscendant;

/// <summary>
/// Read-only "what does the dog actually do when you log in far from it?" probe.
///
/// The question it answers: if a companion is left hundreds of metres behind and the player logs out
/// and back in, does the game walk it home, teleport it, or leave it standing? Nothing in the shipped
/// assemblies settles that - the interop build is field-offset stubs, so the behaviour can only be
/// measured. Deliberately writes NOTHING to the game: no teleports, no quest edits, no position writes.
///
/// Output is a 2s heartbeat for the first 30s after the first sighting (enough to see whether the
/// distance is closing), then a summary at 2 minutes with an explicit verdict. If the log shows it
/// closing, vanilla paths pets and a "snap back" feature would be redundant; if the number sits still,
/// a walk-back gate is the fix.
/// </summary>
public class LoginProbe : MonoBehaviour
{
    public LoginProbe(IntPtr ptr) : base(ptr) { }

    private float _nextSample;
    private float _deadline;
    private float _started = -1f;
    private int _samples;
    private int _beats;

    private Vector3 _lastPos;
    private bool _haveLast;
    private float _movedTotal;
    private float _firstDist = -1f;
    private float _minDist = float.MaxValue;
    private float _lastDist = -1f;
    private string _petName = "pet";
    private bool _sighted;
    private bool _noPetNoted;

    private void Start()
    {
        // Give the world a moment to place the player and spawn pets before the first sample.
        _deadline = Time.unscaledTime + 120f;
        _nextSample = Time.unscaledTime + 3f;
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        if (now < _nextSample) return;
        _nextSample = now + 2f;

        try { Sample(now); }
        catch (Exception e)
        {
            Plugin.L.LogWarning($"[login] probe stopped: {e.GetType().Name}: {e.Message}");
            enabled = false;
        }
    }

    private void Sample(float now)
    {
        PlayerCharacter player = Inheritance.CachedPlayer;
        if (player == null)
        {
            try { player = UnityEngine.Object.FindObjectOfType<PlayerCharacter>(); } catch { }
        }
        if (player == null) return;          // still loading; say nothing, the heartbeat below covers it

        if (_started < 0f)
        {
            _started = now;
            Plugin.L.LogInfo("[login] player placed - starting companion follow probe (read-only)");
        }

        Pet pet = FindPet();
        if (pet == null)
        {
            if (!_noPetNoted)
            {
                _noPetNoted = true;
                Plugin.L.LogInfo("[login] no Pet component in the loaded world yet");
            }
            return;
        }

        Vector3 pPos, petPos;
        try { pPos = player.transform.position; petPos = pet.transform.position; }
        catch { return; }

        float dist = Vector3.Distance(pPos, petPos);
        float moved = 0f;
        if (_haveLast) moved = Vector3.Distance(petPos, _lastPos);
        _lastPos = petPos;
        _haveLast = true;
        _movedTotal += moved;
        _samples++;

        if (_firstDist < 0f) _firstDist = dist;
        if (dist < _minDist) _minDist = dist;
        _lastDist = dist;

        bool hostOk = false;
        Vector3 hostPos = Vector3.zero;
        try { hostOk = pet.TryGetHostPosition(out hostPos); } catch { }
        bool kennel = false;
        try { kennel = pet.TryGetHostKennel(out Kennel _); } catch { }
        bool hostile = false;
        try { hostile = pet.IsHostile; } catch { }

        float t = now - _started;

        if (!_sighted)
        {
            _sighted = true;
            string gname = "pet";
            try { gname = pet.gameObject.name; } catch { }
            _petName = gname;
            Plugin.L.LogInfo($"[login] companion sighted: {_petName} at {dist:0.0}m " +
                             $"(hostOk={hostOk} kennel={kennel} hostile={hostile})");
        }

        // 2s heartbeat for the first 30s: this is the window where a path or a warp would show up.
        if (t <= 30f)
        {
            _beats++;
            Plugin.L.LogInfo($"[login] +{t:0}s {_petName} dist {dist:0.0}m " +
                             $"moved {moved:0.0}m/2s (total {_movedTotal:0.0}m) " +
                             $"hostOk={hostOk} kennel={kennel} hostile={hostile}");
        }
        else if (_beats > 0 && t > 30f)
        {
            _beats = 0;
            Plugin.L.LogInfo($"[login] heartbeat ends at +{t:0}s, dist {dist:0.0}m " +
                             $"(summary at +120s)");
        }

        if (t >= 118f) Verdict();
    }

    private void Verdict()
    {
        float closed = _firstDist - _lastDist;
        string verdict;
        if (_firstDist < 20f)
            verdict = "companion was already beside the player - nothing to explain";
        else if (closed > 15f)
            verdict = $"vanilla DOES close the gap (walked or warped {closed:0.0}m) - a 'snap back' feature " +
                      "would duplicate existing behaviour";
        else if (_movedTotal > 25f)
            verdict = $"companion moved {_movedTotal:0.0}m but closed only {closed:0.0}m - it is wandering, " +
                      "not pathing home; a walk-back gate is justified";
        else
            verdict = $"companion barely moved ({_movedTotal:0.0}m) and closed {closed:0.0}m - vanilla leaves " +
                      "it where it was, so a recall feature is the fix";

        Plugin.L.LogInfo($"[login] VERDICT after {_samples} samples: {verdict} " +
                         $"(first {_firstDist:0.0}m, closest {_minDist:0.0}m, last {_lastDist:0.0}m)");
        enabled = false;
    }

    private static Pet FindPet()
    {
        try
        {
            var all = UnityEngine.Object.FindObjectsOfType<Pet>();
            if (all != null)
                foreach (var p in all)
                    if (p != null) return p;
        }
        catch { }

        // Fallback: scene-wide scan by type, for the case the generic helper is not generated.
        try
        {
            var objs = Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<Pet>());
            if (objs != null)
                foreach (var o in objs)
                {
                    if (o == null) continue;
                    var p = o.TryCast<Pet>();
                    if (p != null) return p;
                }
        }
        catch { }
        return null;
    }
}
