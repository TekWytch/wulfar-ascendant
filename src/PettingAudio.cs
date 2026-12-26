using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SSSGame;
using UnityEngine;

namespace Aelith.WulfarAscendant;

/// <summary>
/// The bark of a happy dog that sounds like a dying one.
///
/// When a petting cycle completes - the player's, or a villager's - the dog fires the "Petted"
/// animation event, and in the prefab that event is wired to one of the "Dog Cries (High Pitched
/// Cry)" clips, the same family used for going down in a fight. Result: you finish scratching a
/// dog's ears and it screams like it just got bitten in half.
///
/// The wiring lives in the prefab, not in code, so there is no field to set and no logic to
/// change. What there is, is one narrow doorway: every one of those sounds passes through
/// AnimatorEventPlaySounds.SoundEvent's play methods, and that entry carries the animator event
/// name that triggered it. So we stand in the doorway, read the name, and let the petting one
/// through at zero. The clip asset itself is untouched, which matters: a dog that genuinely dies
/// still gets its cry, because that is a different event name.
///
/// Villagers are covered by the same patch - they pet the same dog prefab.
///
/// Event logging is on by default so the first petting in the log tells us the event name and the
/// clip names actually in use. Confirm it, then set [Petting] LogSoundEvents to false.
internal static class PettingAudio
{
    private static readonly HashSet<string> Logged = new();
    private static string[] _mutedNames = new[] { "Petted" };

    internal static void Install(Harmony h)
    {
        try
        {
            var raw = Cfg.PetMuteEvents.Value;
            var parts = new List<string>();
            foreach (var s in raw.Split(','))
            {
                var t = s.Trim();
                if (t.Length > 0) parts.Add(t);
            }
            if (parts.Count > 0) _mutedNames = parts.ToArray();
        }
        catch { _mutedNames = new[] { "Petted" }; }

        try
        {
            h.PatchAll(typeof(PettingAudioPatches));
            Plugin.L.LogInfo("[petting] sound gate installed; mute=" +
                             $"{Cfg.PetMuteComplete.Value}, event(s): {string.Join(", ", _mutedNames)}, " +
                             $"log={Cfg.PetLogSoundEvents.Value}");
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning("[petting] could not patch the sound gate " +
                                $"({e.GetType().Name}: {e.Message}); the petting cry keeps playing " +
                                "this session.");
        }
    }

    internal static bool ShouldMute(AnimatorEventPlaySounds.SoundEvent ev)
    {
        if (ev == null || !Cfg.PetMuteComplete.Value) return false;
        string name;
        try { name = ev.animatorEvent; }
        catch { return false; }
        if (string.IsNullOrEmpty(name)) return false;

        foreach (var m in _mutedNames)
            if (string.Equals(name, m, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>One line per (event, clip list) pair per session: enough to identify the wiring,
    /// not enough to spam a long play session.</summary>
    internal static void LogEvent(AnimatorEventPlaySounds.SoundEvent ev, bool muted)
    {
        if (!Cfg.PetLogSoundEvents.Value) return;
        try
        {
            string name = ev.animatorEvent ?? "?";
            string clips = ClipsOf(ev);
            if (!Logged.Add(name + "|" + clips)) return;
            Plugin.L.LogInfo($"[petting] animator event \"{name}\" -> {clips}" + (muted ? "  (muted)" : ""));
        }
        catch { }
    }

    internal static string ClipsOf(AnimatorEventPlaySounds.SoundEvent ev)
    {
        try
        {
            var list = ev.soundsList;
            if (list == null) return "<no sound list>";
            var clips = list.clips;
            if (clips == null || clips.Count == 0) return "<empty sound list>";
            var names = new List<string>(clips.Count);
            foreach (var c in clips)
                if (c != null) names.Add(c.name);
            return names.Count == 0 ? "<null clips>" : string.Join(", ", names);
        }
        catch (Exception e) { return "<unreadable: " + e.GetType().Name + ">"; }
    }
}

[HarmonyPatch]
internal static class PettingAudioPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        // Every way a SoundEvent can reach an AudioSource. Prefixes, so the original never runs
        // when we decide to drop the sound. DeclaredOnly + name match because several of these
        // are overloaded and AccessTools.Method by name alone throws on ambiguity.
        var t = typeof(AnimatorEventPlaySounds.SoundEvent);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public |
                                   BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var m in t.GetMethods(flags))
        {
            switch (m.Name)
            {
                case "PlayOneShot":
                case "PlayOneShotAtPoint":
                case "PlayOneShotSpawned":
                case "PlayDirectly":
                    yield return m;
                    break;
            }
        }
    }

    private static bool Prefix(AnimatorEventPlaySounds.SoundEvent __instance)
    {
        try
        {
            bool mute = PettingAudio.ShouldMute(__instance);
            PettingAudio.LogEvent(__instance, mute);
            if (mute) return false;
        }
        catch { }
        return true;
    }
}

/// <summary>
/// Second opinion, logging only. If the cry turns out to bypass AnimatorEventPlaySounds - a
/// legacy animation event wired straight to an AudioSource, say - the table dump stays silent and
/// we would be fixing the wrong door. So this logs every one-shot that originates on a dog,
/// whichever route it took. Deduped per (clip, source) so a bark-heavy walk does not flood.
/// Cached by GameObject id: this hook fires for every sound in the game and GetComponentInParent
/// on each one would be a real frame cost.
/// </summary>
[HarmonyPatch]
internal static class PettingAudioOneShotProbe
{
    private static readonly Dictionary<int, bool> IsDog = new();
    private static readonly HashSet<string> Seen = new();

    private static IEnumerable<MethodBase> TargetMethods()
    {
        var t = typeof(AudioSource);
        foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            if (m.Name == "PlayOneShot") yield return m;
    }

    private static void Prefix(AudioSource __instance, AudioClip clip)
    {
        if (!Cfg.PetLogOneShots.Value || clip == null || __instance == null) return;
        try
        {
            int id = __instance.gameObject.GetInstanceID();
            if (!IsDog.TryGetValue(id, out bool dog))
            {
                dog = __instance.GetComponentInParent<Pet>() != null;
                if (IsDog.Count > 4096) IsDog.Clear();
                IsDog[id] = dog;
            }
            if (!dog) return;
            string key = clip.name + "|" + __instance.name;
            if (!Seen.Add(key)) return;
            Plugin.L.LogInfo($"[petting] one-shot \"{clip.name}\" on {__instance.name} " +
                             $"({__instance.gameObject.name}) len={clip.length:0.00}s");
        }
        catch { }
    }
}
