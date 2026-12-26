# ASKA — Wulfar Ascendant

**Greetings, jarls and shield-bitten wanderers.** You have a hound, and your hound has a problem, and I, Hárekr Fentansson Muði, have noticed both. His belly is empty beside a full trough. His teeth are the teeth of a three-day-old pup while your sword sings. And when the dead men come, he stands there in his bare skin like a thrall at a wedding.

I bring you the corrections. **The hunger** — he walks to the food he can smell instead of starving politely beside it. **The bite** — his damage follows your expertise. **The hide** — he keeps a health pool worth the name and takes a bite the way a dog takes a bite. **The inheritance** — he carries a share of your weapon's weight and your armour's stubbornness.

*None of this brings back the hound you have already buried. I have made my peace with that. I have not made my peace with the rest of it.*

*And the ledger, plainly, because a fine phrase is no substitute for a specification:* every lever is in its own config section, every one has an off switch, and every default is printed below. Nothing here changes the player, the enemies, or the save format.

---

## Install

Requires **BepInExPack IL2CPP 6.0.788**. Drop `BepInEx/plugins/WulfarAscendant.dll` into the ASKA install and start the game. Client-side only — a dedicated server does not need it. Safe on an existing save: nothing is written to disk, and deleting the DLL removes every change.

## What 0.6.0 fixes

Pet a dog, finish the cycle, and ASKA plays one of its six *Dog Cries (High Pitched Cry)* clips — the family a dog uses while it is being killed. The reward for a good boy sounded like you had put your boot through him.

The clip is fine. The **wiring** was wrong: the prefab binds the animator event `Petted` straight to that cry list. So the gate sits where the sounds are actually played and lets `Petted` through at zero.

- The cry clips are untouched. A dog that genuinely goes down still cries, and villagers petting the same prefab pass through the same gate. This is a mute on one event, not a replacement of a sound.
- It ships **on** — a screaming dog is nobody's design choice. `MuteCompleteSound = false` returns vanilla behaviour without reinstalling.
- `LogSoundEvents` and `MuteEventNames` exist so a future patch that renames the event fails loudly instead of quietly bringing the screams back.
- Nothing in feeding, scaling, survival, damage, inheritance or breeding moved in this release.

## The levers

Everything lives in `BepInEx/config/com.aelith.aska.wulfar_ascendant.cfg`, generated on first launch.

| Section | Does |
|---|---|
| `[Dogs]` | Feeding rewrite: dogs walk to the food they can smell |
| `[Damage]` | Pet damage follows your expertise |
| `[DogSurvival]` | Health pool, bite response, the vitality floor |
| `[Inheritance]` | Weapon weight and armour stubbornness pass to the hound |
| `[Breeding]` | Opt-in breeding loop — `Enabled = false` by default |
| `[Petting]` | The cry mute, and the probes that found it |

## Where it stops

- **The threat axis is a measured no-op.** `Attribute_ThreatScore` is absent on every creature in the game, so no multiplier on it can bind. Do not buy this mod for aggro control.
- **Caves are not supported.** A cave is a world-context switch, not a doorway.
- **`MaxDogs` counts a boxed pup twice,** so the cap lands around four grown dogs plus two pups. Safe direction; it never overfills.

Four more limits, the full config reference, and every measurement behind the claims are in **`TECHNICAL-NOTES.md`**, shipped in this download and at the source link below. If you want to check the work rather than take my word, that is the document to open.

## Source and licence

MIT. Source, full commit history and each version's diff: <https://github.com/TekWytch/wulfar-ascendant>.

## AI disclosure

Plain English, because this is the one section where the voice would be a liability.

**The code and the prose were drafted with an AI agent.** The work is developer-led: direction, diagnosis of in-game behaviour, play-testing and every release decision are mine — Aelith, Aelith Creative. The agent wrote much of the code and documentation under that direction, and I reviewed and edited what shipped.

- **Tooling.** Nous Research Hermes agent (Sophia), running DeepSeek V4.1 Flash. Every build has recorded it in the assembly metadata since 0.4.1 — `AI_Assisted_Creation` and `AI_Model_Vendor2`; check with `strings -a WulfarAscendant.dll | grep AI_`.
- **What the AI produced.** C# source drafts across `src/` (Harmony patches, config bindings, diagnostic probes); log analysis used to form each diagnosis; drafts of this README, `TECHNICAL-NOTES.md`, the CHANGELOG, the release notes and the mod page — all edited by me before release.
- **What the AI did not produce.** None of the findings. The seven `FSM_PetFindFood` variants, the `Petted` event wiring, the three failed damage gates and the moveset numbers all came from live sessions and log reads on my own install. No behaviour claim in these documents is inferred from source code alone.
- **Development history.** Public commit history and per-version diffs: <https://github.com/TekWytch/wulfar-ascendant>. The private canon history, including the versions that failed, goes back further and can be produced on request.
