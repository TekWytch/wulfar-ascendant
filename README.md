# Wulfar Ascendant

Wulfar Ascendant is a client-side BepInEx mod for ASKA that reworks the game's dogs: how they find food, how their combat damage scales, how much damage they take, what they inherit from your gear, and — optionally — breeding. It also fixes the sound that plays when you finish petting one.

It adds no creatures, items or assets. It changes how existing pet systems behave, writes nothing to the save file, and puts every change behind a config key. Delete the DLL and the game is vanilla again.

## What it does

| Config section | What it changes | State |
|---|---|---|
| `[Feeding]` | Rewrites the pet food search so a hungry dog looks for food across the map instead of inside a small box around itself. Ranges widen, container depth rises, and the kennel-premise restriction is lifted. | on |
| `[Dogs]` | Rewrites `Moveset_DogCombatLeveling` in memory so dog combat expertise actually accrues: sword-rate gain, sword-rate damage weight, a higher base bite and a rescaled damage curve. The expertise cap stays at vanilla. | on |
| `[Damage]` | Multiplies damage a pet **deals** at the damage event. | ×2.5 |
| `[DogSurvival]` | Cuts damage a pet **takes** by 30 % and raises any pet below 195 vitality up to it, with current health rescaled so it is a bigger pool at the same percentage, not a free heal. | on |
| `[Inheritance]` | The dog takes 30 % of your armour total as damage reduction, and 30 % of your equipped weapon's roll midpoint as a flat bonus on its bite. Read from your own gear; capped so it cannot snowball. | on |
| `[Breeding]` | Opt-in breeding loop with coat inheritance. Requires a kennel with a known dog-box species. | **off** |
| `[Petting]` | Mutes the death-cry clip on the petting event. | on |

## Why each one exists

**Food.** ASKA ships seven variants of `FSM_PetFindFood`, and they disagree. Search radii run from 15 m to 80 m depending on which variant your dog uses, and three of the seven refuse to leave the kennel premise while suffering. A dog on a small variant is not forgetting to eat — it is looking, inside a box far smaller than the room it is standing in. The mod rewrites the search once per variant, and never shrinks a value the game already set higher.

**Combat scaling.** The dog's moveset is tuned to fall off a cliff: expertise caps at 25 where a sword caps at 100, it gains at half a sword's rate, it gets 1 % damage per proficiency point where a sword gets 33 %, and its curve starts at a 65 % penalty. Four nerfs stacked on one animal. The mod rewrites those fields in memory and leaves the cap alone, so the dog becomes worth feeding without becoming a second player.

**Damage.** With the moveset fixed, a multiplier on pet-dealt damage is what turns a bitten ankle into a bite. It is applied at the damage event across every entry point.

**Survival.** Two dogs in the same save carry 195 vitality and one carries 100, so the same den pull that leaves one at half health kills the other outright. That is a data inconsistency, not a difficulty setting. The floor raises base vitality as an additive modifier and rescales current health with it.

**Inheritance.** Vanilla has no link between your gear and your pet at all. Weapon bonus is read from the weapon that actually delivered your last swing, so it follows you when you swap; armour is read as a fraction of your own total. Both are applied by this mod at the damage event rather than by writing attributes onto the pet.

**Breeding.** The base game has no dog breeding — the only breeder in ASKA is the smolkr. Because a walking dog carries no readable sex, the rule is Valheim's: two grown dogs of the same kennel in range. The pup is minted as a dog box, flagged immature and handed to the kennel, so it spawns and saves through the game's own path. Ships off.

**Petting.** Finish a pet cycle in vanilla and the game plays one of its six `Dog Cries (High Pitched Cry)` clips — the family a dog uses while it is being killed. No code chooses that clip: the dog prefab wires the animator event `Petted` straight to that sound list. The mod gates the event where the sounds are actually played and lets `Petted` through at zero. The clips are untouched, so a dog that genuinely goes down still cries, and villagers petting the same prefab pass the same gate.

## Install

Requires **BepInExPack IL2CPP 6.0.788**. Drop `BepInEx/plugins/WulfarAscendant.dll` into the ASKA install and start the game. Client-side only — a dedicated server does not need it. Safe on an existing save; nothing is written to disk.

## Config

The config generates at `BepInEx/config/com.aelith.aska.wulfar_ascendant.cfg` on first launch, with a comment on every key. The full reference — every key, default and explanation — is in `TECHNICAL-NOTES.md`.

## Where it stops

- **The threat axis is a measured no-op.** `Attribute_ThreatScore` is absent on every creature in the game, so no multiplier on it can bind. Do not install this for aggro control.
- **Caves are not supported.** A cave is a world-context switch, not a doorway, so the mod does not follow a pet into one.
- **The dog allowance is the settlement's militia,** so it counts the whole save — dogs kept at an outpost and pups still sitting in a pen as boxes all consume it. With `MilitiaDogRatio = 1`, a tier 3 Eye of Odin (10 militia) allows 10 dogs and upgrading the Eye is what raises the allowance.
- **`MaxDogs` counts a boxed pup twice,** so the breeding cap lands around four grown dogs plus two pups. It errs toward underfilling.
- **Weapon inheritance needs one swing.** With no fallback weapon value, the bonus starts after you have hit something in that session.
- **Two kennels close together can claim each other's dogs,** because a released dog carries no kennel id and membership falls back to position.

Four more limits, plus the measurements behind every claim above, are in **`TECHNICAL-NOTES.md`** — shipped in this download and in the public repo. That document carries the tables, the log lines and the versions that failed; the page you are reading is the summary.

## Known issues and open questions

This section exists because the mod's claims should be checkable, and a few of them are not yet checked. Everything below is a real gap, not a roadmap tease.

**The pet survival fix is built, but not yet confirmed in a live fight (0.6.2).** The reasoning came from the logs of a winter invasion, and the compiled behaviour is modelled and checked — but the branch it rewrites only runs when a pet's vitality is below `PetVitalityFloor`, and the only honest way to exercise the zero-health case is to put a dog at zero and reload. That needs a real fight, so it is pending. Until it runs, read the revive path as "compiles, modelled, unverified in game". The line to look for in the log is `REVIVE downed pet`; before 0.6.2 the same situation logged a percentage, as if the dog had been alive with health to spare.

**Not every dog joins a pack fight.** Over one invasion, three of seven dogs engaged while the rest stayed near the player. Whether that is aggro radius, a per-pet gate, or the engagement range in the game's own data is not known. Nothing in the mod claims to change it and no fix is attempted here — it is written down so that "the pack fights" is not read as a promise.

**The floor only ever raises vitality.** A dog below `PetVitalityFloor` is lifted to it on the next load, and it does not come back down afterwards. Changing `ReviveFraction` later does not retroactively shrink a pool that has already been raised. This is also why a wounded dog's numbers can look like a free heal: to reach the floor it has to be lifted to it.

**The kennel trough ships vanilla (0.6.11).** 0.6.9 and 0.6.10 raised kennel trough slots so one slot held 10 or 20 food. A vanilla dedicated server rejects that: it treats raw red meat as *uncountable* (depth 1), discards every client-side stack, and keeps crediting roughly one item per slot while your UI shows a full trough — a dog can starve in front of it. `KennelFoodStackSize = 1` with `KennelFoodFullStacks = false` installs no trough patch at all, which is the 0.6.11 default. Re-enabling it is only valid when the server runs the same build.

## Source and licence

MIT. The full text travels inside every download as `LICENSE.txt`, beside the DLL, and is readable at <https://github.com/TekWytch/wulfar-ascendant/blob/main/LICENSE> — so the terms are never a link you have to chase.

Source, commit history and per-version diffs: <https://github.com/TekWytch/wulfar-ascendant>.

## AI disclosure

**The code and the prose were drafted with an AI agent.** Direction, diagnosis of in-game behaviour, play-testing and every release decision are mine — Aelith, of Aelith Creative. The agent wrote much of the code and documentation under that direction; I reviewed and edited what shipped.

- **Tooling.** Nous Research Hermes agent (Sophia), running DeepSeek V4.1 Flash. Every build records it in the assembly metadata — `AI_Assisted_Creation` and `AI_Model_Vendor2`; check with `strings -a WulfarAscendant.dll | grep AI_`.
- **What the AI produced.** C# source drafts across `src/` (Harmony patches, config bindings, diagnostic probes); log analysis used to form each diagnosis; drafts of this README, `TECHNICAL-NOTES.md`, the CHANGELOG, the release notes and the mod page — all edited by me before release.
- **What the AI did not produce.** None of the findings. The seven `FSM_PetFindFood` variants, the `Petted` event wiring, the failed damage gates and the moveset numbers came from live sessions and log reads on my own install. No behaviour claim in these documents is inferred from source code alone.
- **Development history.** Public commit history and per-version diffs: <https://github.com/TekWytch/wulfar-ascendant>. The private canon history, including the versions that failed, goes back further and can be produced on request.

## Screenshots

![Wulfar mid-pet, the fight-death cry gated out](https://raw.githubusercontent.com/TekWytch/wulfar-ascendant/main/docs/screenshots/wulfar-ascendant-01.png)

Mid-pet in the wild. The animator event that used to fire the fight-death cry on every successful pet is gated out by 0.6.0.
