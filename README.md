# ASKA — Wulfar Ascendant

**Greetings, jarls and shield-bitten wanderers.** You have a hound, and your hound has a problem, and I, Hárekr Fentansson Muði, have noticed both. His belly is empty beside a full trough. His teeth are the teeth of a three-day-old pup while your sword sings. And when the dead men come, he stands there in his bare skin like a thrall at a wedding.

I bring you the corrections. **The hunger** — he walks to the food he can smell instead of starving politely beside it. **The bite** — his damage follows your expertise. **The hide** — he keeps a health pool worth the name and takes a bite the way a dog takes a bite. **The inheritance** — he carries a share of your weapon's weight and your armour's stubbornness.

*None of this brings back the hound you have already buried. I have made my peace with that. I have not made my peace with the rest of it.*

*And the ledger, plainly, because a fine phrase is no substitute for a specification:* every lever is in its own config section, every one has an off switch, and every default is printed below. Nothing here changes the player, the enemies, or the save format.

Nothing suppresses starvation, and nothing touches `_OnHungerChanged`, so it coexists with the other dog mods rather than fighting them for the same method.

---

## 1. The starvation bug (why a dog dies beside a full feeder)

ASKA does not have one "find pet food" behaviour. It ships **seven** variants of `FSM_PetFindFood`, and they have drifted apart. Values read straight out of `SSSGame_AI_FSM_FSM_PetFindFood.json`:

| variant | world | when hungry | storage | container depth | kennel premise only | may leave kennel while suffering |
|---|---|---|---|---|---|---|
| `DogIdleQuest` | 80 m | 120 m | −1/−1 | 100 | no | **yes** |
| `DogPartyFollowQuest` | 16 m | **15 m** | 16/15 | 100 | no | **no** |
| `PupIdleQuest` | 15 m | 15 m | 15/15 | 0 | **yes** | no |
| `KycklingChickQuest` | 15 m | 15 m | 15/15 | 0 | no | no |
| `KycklingIdleQuest` | 15 m | 15 m | 15/15 | 0 | **yes** | no |
| `SmolkrIdleQuest` | 15 m | 15 m | 15/15 | 0 | **yes** | no |
| `SmolkrKittenQuest` | 15 m | 15 m | 15/15 | 0 | no | no |

Three things fall out of that table:

1. **A dog that follows you gets the worst profile in the game.** Parked at the kennel it runs `DogIdleQuest` — 80 m, 120 m while hungry, may step outside the kennel when suffering. The moment it follows the party it runs `DogPartyFollowQuest`: 16 m, and **15 m when hungry** — one metre *less* than when it is not hungry. The one time it most needs to look further, it looks less far.
2. **Six of the seven refuse to leave the kennel search space while suffering,** and the premise restriction is on for three of them outright.
3. **Five of the seven have container depth 0** — top level only. Food inside a feeder, trough or chest is not even a candidate.

So the dog is not forgetting to eat. It is looking, inside a box far smaller than the room it is standing in.

### The fix (`[Feeding]`)

`FSM_PetFindFood.OnStateEnter` is prefixed once per variant — the action is a `ScriptableObject` shared by every pet of that variant, so this is one rewrite per variant, not per animal — and the search is normalised:

- ranges widened to config. **`Never shrink`**: a larger vanilla value is left alone and vanilla's `−1` sentinel is honoured;
- container depth raised;
- world-item and storage search forced on;
- kennel premise restriction cleared, leaving-kennel-while-suffering enabled, and for mature pets the host-kennel pin released.

Nothing is written to disk. Every value is re-read at the next search and re-applied if the game or another mod changes it.

Confirmed in a live log:

```
[feed] DogPartyFollowQuest: worldRange 16->120, worldRangeHungry 15->120,
       storageRange 16->120, storageRangeHungry 15->120, outsideIfSuffering on
[feed] DogIdleQuest: worldRange 80->120, hostKennelOnly off
```

---

## 2. Making the dog worth the kibble (`[Dogs]`)

`Moveset_DogCombatLeveling` against a player weapon, out of the asset:

| field | dog | sword | club |
|---|---|---|---|
| `levelingPath.expertiseCap` | **25** | 100 | 100 |
| `expertiseGainMultiplier` | **1.0** | 1.6 | 1.6 |
| `attributeWeights[]` | **0.01** | 0.33 × 3 | 0.66 + 0.33 |
| `expertiseCapMultiplierCurve` | **0.35 → 2.0** | 1.0 → 4.02 | 1.0 → 4.02 |
| `baseUnarmedDamage` | 2.0 | 2.0 | 2.0 |

Four nerfs stacked on one animal: it learns slower, caps at a quarter of the expertise, gets 1 % damage per proficiency point where a sword gets 33 %, and starts its damage curve at a 65 % penalty it never climbs out of. The dog is not under-tuned at the edges — it is tuned to fall off a cliff.

The plugin rewrites that loaded asset in memory:

| field | vanilla | shipped default |
|---|---|---|
| `expertiseGainMultiplier` | 1.0 | **1.6** (a sword's rate) |
| `attributeWeights` | 0.01 | **0.33** |
| `baseUnarmedDamage` | 2.0 | **8.0** |
| `expertiseCapMultiplierCurve` | 0.35 → 2.0 | **×2** — 0.7 → 4.0 |
| `expertiseCap` | 25 | **25, unchanged** (`-1` = leave vanilla) |

The cap is deliberately left alone. Gain, weight, base damage and curve do the work, and a dog that caps sooner does not snowball into a second player. `ExpertiseCap = 100` walks the whole road if you want it.

**One thing the probe settled, and it matters.** Three formulas fit the decompiled damage path and they disagree by orders of magnitude past expertise 25: additive (`base + weight × exp`, gentle), exponential (`base × (1 + weight)^exp`, absurd — 5.9e13 at cap), and cap-normalised (`base × weight × curve(exp/cap)`), where *raising the cap can make the dog weaker*. The third is the trap. A live session settled the direction: with the vanilla asset dumped before the rewrite

```
[probe] Moveset_DogCombatLeveling LIVE: expertiseCap=25 gainMult=1 weight=1x0.01 curve=[0->0.35, 1->2] baseUnarmed=2
[scale] Moveset_DogCombatLeveling: expertiseCap 25->100, gainMult 1->1.6, damageWeight 0.01->0.33
```

expertise climbed 1.9 → 3.8 → 9.0 → 13.8 → 18.6 → 23.4 → 26.6 → 31.7. Steps of +4.8 are vanilla's +3.0 times `gainMult` 1.6, so the learning-rate lever binds, and expertise crosses the old ceiling of 25 — which is why the curve is rescaled here rather than the cap simply raised.

---

## 3. Pet damage (`[Damage]`)

`PetDamageMultiplier = 2.5` on damage a pet **deals**, applied at the damage event: twelve entry points hooked, zero skipped. With the moveset rewrite this is what turns a bitten ankle into a bite.

Getting this right took three attempts, and the failures are worth naming because they are the same failure: **a lever bolted to nothing.** 0.1.4 gated on `damage.result > 0`, but at prefix time `result` is still 0 — the game fills it during the call — so the gate rejected every hit. 0.2.0 gated weapon inheritance on `damageDealer is PlayerCharacter`, and `damageDealer` is an interface proxy, not the component, so that cast was false on every call. 0.2.1 pointed the fixed detection at `baseDamage`, which measures **0.00** on a player swing. Each version logged its own evidence, which is the only reason they were findable.

---

## 4. Survival (`[DogSurvival]`)

Two dogs carry 195 vitality; one carries **100**. The same den pull that leaves a 195 dog at 53 % kills a 100 dog outright. That is not a difficulty setting, it is a data bug.

- `IncomingDamageMultiplier = 0.7` — flat hide. Damage a pet **takes** is cut by 30 %.
- `VitalityFloor = 195` — any pet below 195 `Attribute_Vitality` is raised to it, applied as an **add** modifier and never a set, with current health rescaled by the same ratio, so the dog gets a bigger pool at the same percentage rather than a free heal.
- `PetThreatScore = 0` — the threat axis is a measured no-op; see the honest limits.

---

## 5. The inheritance — the hound bites as your arm bites (`[Inheritance]`)

The hunter-pet bargain, assembled only out of what the game will actually tell us.

**Weapon.** The bonus is read off *your own last swing*, from the weapon that delivered it: every damage event carries a `DamageData.weapon` (`WeaponizedItem`), and its `WeaponInfo.damageValues` is the item's own roll range. The mod caches the midpoint and adds `WeaponInheritFraction` (30 %) of it to every pet bite as a flat bonus, capped at `WeaponInheritCap` (15) so a greatsword cannot snowball with the 2.5× multiplier. That is item truth — no inventory walking — and it follows you when you swap to the greatsword you just looted. Weapons measure 4-5 (flimsy club) to 16-18 (Draugar greatsword), so the bonus climbs from roughly +1.3 to +5.1 over a playthrough and then meets the cap.

`WeaponFallbackDamage = 0` means **no bonus until you have hit something this session.** That is deliberate: a guessed default weapon would be worse than none. It is also why a quiet session shows no inheritance event in the log — the lever is waiting for a swing, not broken.

**Armour.** The dog counts `ArmorInheritFraction` (30 %) of your `Attribute_Armor` total as its own: `reduction = inherited / (inherited + ArmorMitigationK)`, capped at `ArmorMitigationCap` (0.6). Leather is ~10 a piece, plate 60-80, so a full kit is low hundreds — at K 150 that is ~6 % off a leather kit and ~29 % off plate. The reduction is applied by this mod **at the damage event**, not by writing an Armour attribute onto the pet: ASKA's native mitigation is not verifiable from the decompile, and an unverifiable lever is not a fix.

**Read-only on your side of the ledger.** `ObservePlayerHit` only reads. The reduction prefix acts solely when the *receiver* resolves to a `Pet`; your health, the mobs' health and the dog's outgoing damage are never touched. `[Inheritance] LogFirstNApplications` (6) prints exactly what happened, including the two one-shot probes that name whatever the game really hands the pipeline:

```
[inherit] player swing 17.00 from weapon range weapon=DraugarGreatsword[16.00-18.00] (base 0.00, bonus 3.85, result 25.24) -> dog flat bonus 5.10 on Dog_1
[inherit] Dog_1 -29% on incoming (host armour 200, inherited 60, K 150) base 24.00->17.04
```

---

## 6. Breeding (`[Breeding]`)

Verified in a live save: two pups born in two different sessions, both spawned, both persisted through a reload, both wearing an inherited coat. Ships **off by default** — turn it on to use it.

`[Breeding]` uses Valheim's rule because ASKA stores sex only on the dog-box *item*: a dog that is walking around has no readable sex, so "two grown dogs of this kennel in range" is the only honest predicate. The pup is minted as a dog box, flagged immature and handed to the kennel, so it spawns and saves through the game's own path. Every decision prints once with its reason — `[breed] waiting: pen full: 8 of 8 dogs`, or `[breed] pup: … added=1, post-add flag reads immature` — and if a kennel has never held a box it says `no dog-box species known yet` instead of guessing a species.

**The coat is inherited, and that is the one invented rule here.** Colour lives on the dog-box item as a single 0-1 float, which the kennel copies onto the dog when it spawns it. The pup's box is written with the parents' midpoint, a small drift and a rare full mutation before it is handed over: `[breed] coat: inherited 0.72+0.84 -> 0.73 (drift -0.06); box reads 0.73`, and the spawned dog samples back at `coat 0.73`. Nothing inherited before this mod did it, because the base game has no dog breeding at all.

**A pup's save record is the box, not the dog.** In a save holding six dogs, `petId` carried four records — the four adults — while both pups persisted as boxes in the kennel's own container and re-spawned on load. Two consequences worth knowing: a kennel tooltip that counts pups is reading those boxes and is correct even when a pup has not spawned into the scene yet, and a pup that looks missing right after a reload is a loading-order question, not a lost animal.

Evidence, same discipline as everything else here:

| claim | evidence in the log |
|---|---|
| a pup is born and spawned | `[breed] pup: … added=1, post-add flag reads immature` -> `[audit] change: dogs 5->6` |
| the coat is inherited, not rolled | `coat: inherited 0.72+0.84 -> 0.73 (drift -0.06)`; `new dog sampled, coat 0.73` |
| two pups coexist | `[audit] pups: 2 immature dog(s) in world; pen box container holds 2 box(es)` |
| pups survive a save and reload | both re-spawned on the next login, ages 0.192 and 0.241, within 2.4 m of their kennel |
| only the matured pup's box retires | `pups: 2 immature dog(s) in world; pen box container holds 2 box(es)` for the whole session, then `pups: 1 ...; holds 1 box(es)` on the first pass after the release — the other pup's box was left alone |
| a matured pup becomes a real pet record | save `petId` went 4 records -> 5; the new one carries `upid 0.0000` (the box's inherited colour) and max HP 340 |
| the freed slot refills immediately | `coat: inherited 0.84+0.00 -> 0.42 (drift +0.00)` fifteen seconds after the release, from the newly mature dog and an adult |

---

## 7. The petting cry (`[Petting]`)

Pet a dog in vanilla and, at the end of the cycle, it screams. Not a whine: one of the six `Dog Cries (High Pitched Cry)` clips, the family a dog uses when it is being killed. The reward for a good boy sounds like you just put your boot through him.

No code chooses that clip. The prefab wires the animator event `Petted` to that sound list, and the list happens to be the death-cry list, so the wiring is what is wrong and the audio asset is fine where it is. The event name is the handle: every one of those sounds passes through `AnimatorEventPlaySounds.SoundEvent`'s four play methods with the triggering event sitting on the instance, so the fix stands in that doorway, reads the name, and lets `Petted` through at zero. The clips are untouched — a dog that genuinely goes down still cries, because dying is a different event. Villagers pet the same dog prefab, so they pass the same gate.

| claim | evidence in the log |
|---|---|
| the petting sound is the death-cry list | `animator event "Petted" -> Dog Cries (High Pitched Cry) 1, 2, 3, 4, 5, 6  (muted)` |
| the gate reads the right handle, not a proxy | in the same session every other event logged its own list and played normally — `Bite -> aska_bite1…`, `Eat -> dog_eat1…`, `Foley -> aska_leather_foley1…` |
| it is silent in play | one live pet after the gate went in: no sound at completion |
| the death path survives | death and hurt are separate event names, and no clip asset was modified |

`MuteEventNames` exists so a game patch that renames the event cannot silently un-mute the mod: `LogSoundEvents` prints the real name of every animator event that fires, so re-discovery is one pet away.

---

## What eight hours of play-test actually showed

431 KB of `LogOutput.log`, 2,187 lines from this plugin:

| claim | evidence in the log |
|---|---|
| feeding rewrite binds | `[feed] DogPartyFollowQuest: worldRange 16->120 …` |
| dogs fight and pull aggro | three dogs engaged at threat 15; 146 crawler target evaluations |
| vitality floor applies | `vitality 50->195`, `vitality 50->195`, `vitality 50->340`; `strength 10->25` |
| eating works after the fix | `fed (hunger up)` after a meal taken from the trough |
| no exception from this plugin | six Unity errors in the file: all at session teardown after a normal disconnect, all belonging to the game and another mod |
| the threat axis is inert, and says so | `[tune] threat: no attribute 18 on the pet … remains a no-op` |

The diagnostic probes (`[Threat] EnableTargetProbe`, `[Audit] Enabled`) are **off by default** because they are loud — the target probe alone writes ~2,000 lines in a long session. Both are read-only and safe to switch on when you are chasing an aggro question. They mutate nothing.

---

## Install

Requires **BepInExPack IL2CPP 6.0.788**. Drop `BepInEx/plugins/WulfarAscendant.dll` into the ASKA install and start the game. Client-side only; a dedicated server does not need it.

## Building from source

The plugin compiles against the game's own assemblies, which cannot be redistributed — so a build needs a local ASKA install with BepInEx already deployed once (that is what generates `BepInEx/core` and `BepInEx/interop`):

```sh
cd src
dotnet build -c Release -p:GameDir="/path/to/steamapps/common/ASKA"
```

Requires the .NET SDK (8 or newer). Every game reference is `Private=false`, so no game-derived assembly is ever copied into the output — the build produces `WulfarAscendant.dll` and nothing else.

## Config

`BepInEx/config/com.aelith.aska.wulfar_ascendant.cfg` — generated from the plugin's own bindings, so this is the real list, defaults included:

```ini
[Feeding]
FixFoodSearch = true
    ; Rework the pet food search so a hungry dog can actually reach food it can see.
WorldSearchRange = 120
    ; Metres a pet searches for food dropped in the world (vanilla is 15-16m, 80m for idle dogs).
WorldSearchRangeStarving = 200
    ; Same, while the pet is actually starving.
StorageSearchRange = 120
    ; Metres a pet searches food containers for food (vanilla 15-16m).
StorageSearchRangeStarving = 200
    ; Same, while starving.
ContainerDepth = 100
    ; How deep into nested containers a pet will look.
RelaxKennelRestrictions = true
    ; Clear 'onlySearchInsideKennelPremise' and set 'searchOutsideKennelsIfSuffering'.
ForceSearchSources = true
    ; Ensure both world items and storages are searched.
LogFirstNInterventions = 5
    ; How many range rewrites to log in full detail at Info level (0 = none).

[Diagnostics]
LogEverySearch = false
    ; Log one line per food search: pet, starving state, ranges used, and what changed.
LogDamage = false
    ; Log every damage event involving a pet: base damage, attribute bonus, multiplier, result, plus that pet's live expertise and the current cap.
LogDogStats = false
    ; Log each pet's live expertise and dog combat proficiency, only when the value moves.
DogStatsIntervalSeconds = 5
    ; How often LogDogStats sweeps for pets.

[Dogs]
ApplyDogScaling = true
    ; Rewrite Moveset_DogCombatLeveling in memory so a dog actually scales.
ExpertiseCap = -1
    ; Dog combat expertise cap.
ExpertiseGainMultiplier = 1.6
    ; How fast dog combat expertise accrues.
DamageAttributeWeight = 0.33
    ; Damage gained per point of dog combat proficiency.
DamageCurveScale = 2
    ; Multiply the dog damage-per-expertise curve.
BaseUnarmedDamage = 8
    ; The dog's base damage per bite.

[Damage]
ApplyPetDamageScaling = true
    ; Scale damage a pet DEALS, at the damage event.
PetDamageMultiplier = 2.5
    ; Multiplier on pet-dealt damage.
LogFirstNScalings = 30
    ; How many scaled hits to log once, so a session can prove the multiplier is live (0 = none).
TallyEveryNHits = 8
    ; Print a running per-dog damage tally every N hits (0 = only on audit dumps).

[Inheritance]
WeaponInheritEnabled = true
    ; The dog gains a flat damage bonus derived from YOUR equipped weapon, read off your own last swing (so it always matches the weapon actually in hand).
WeaponInheritFraction = 0.30
    ; Fraction of your measured weapon damage added to each pet bite.
WeaponInheritCap = 15
    ; Hard ceiling on that flat bonus, so a high-end weapon cannot snowball with PetDamageMultiplier.
WeaponFallbackDamage = 0
    ; Weapon damage assumed before your first swing of the session.
ArmorInheritEnabled = true
    ; The dog inherits a slice of YOUR armour and takes less damage.
ArmorInheritFraction = 0.30
    ; Fraction of your total armour the dog counts as its own.
ArmorMitigationK = 150
    ; The curve constant: reduction = inherited / (inherited + K).
ArmorMitigationCap = 0.6
    ; Ceiling on that reduction, 0-1.
LogFirstNApplications = 6
    ; How many inheritance events to log: weapon damage observed, and each armour reduction with the host armour it was computed from (0 = none).

[DogSurvival]
IncomingDamageMultiplier = 0.7
    ; Flat multiplier on damage a PET takes - the Beastmaster hide.
VitalityFloor = 195
    ; Minimum Attribute_Vitality (id 10) for any pet.
PetThreatScore = 0
    ; EXPERIMENTAL.

[Threat]
EnableThreatTuning = true
    ; The dog carries a real threat score, so mobs it engages do not instantly forget it.
DogThreatMultiplier = 1.5
    ; How threatening the dog looks relative to its vanilla score.
EnableTargetProbe = false
    ; READ-ONLY diagnostic, OFF by default.

[Dev]
EnableLoginProbe = false
    ; Read-only diagnostic: on login, samples where the companion is relative to the player for 120s and prints a verdict on whether vanilla walks it hom…

[Audit]
Enabled = false
    ; Read-only kennel/dog reconnaissance, OFF by default.
Key = KeyCode.BackQuote
    ; Key that triggers another audit pass, so the dump can be repeated after feeding the trough, adding a second dog, or a pup maturing.

[Breeding]
Enabled = false
    ; Valheim-style procreation: no sexes, two grown dogs OF THIS KENNEL within range produce a pup.
IntervalSeconds = 15
    ; How often the loop looks for a breeding opportunity.
Radius = 20
    ; Metres between the two grown dogs for them to breed (0 = 20m). Dog-to-dog distance, not distance from the kennel.
MaxRoam = 25
    ; How far from the pen a grown dog may stand and still count for this kennel (0 = trust the pen's own premise collider).
MaxDogs = 8
    ; Hard cap on dogs (pups included) hosted by this kennel.
CooldownMinutes = 20
    ; Minutes before the same kennel breeds again.
RequireFood = true
    ; Only breed when the kennel feeder holds food.
MinFoodItems = 1
    ; How many items the kennel feeder must hold for breeding to be allowed.
InheritCoat = true
    ; Blend the two parents' coat colour into the pup, before the box is handed to the kennel.
CoatJitter = 0.06
    ; How far a pup may drift from the parents' midpoint on the 0-1 colour scale.
CoatMutationChance = 0.05
    ; Chance per pup of ignoring both parents and rolling a completely fresh coat.
RandomCoat = false
    ; Roll a random coat on the pup instead of the item default (only used when inheritance is off).

[Petting]
MuteCompleteSound = true
    ; Drop the sound a dog makes when a petting cycle completes. Vanilla wires that animator event to the Dog Cries (High Pitched Cry) clips, so finishing a pet makes the dog sound like it is dying. Off = vanilla.
MuteEventNames = Petted
    ; Comma-separated animator event names to mute. Only needed if a game patch renames the petting event.
LogSoundEvents = false
    ; Print one line per animator event fired, with the clips it would play, and mark the muted ones. This is the probe that identified the wiring; leave it off.
LogDogOneShots = false
    ; Independent probe: print every AudioSource one-shot that starts on a dog, whichever route it took. For the case where a sound bypasses the event table. Leave it off.

```

Every `[Dogs]` value set to a negative number leaves vanilla untouched. `[Feeding] FixFoodSearch = false` keeps the patch installed but changes nothing, which is the A/B switch.

## Checking it actually took effect

Two lines, once each, on the first food search and the first second of the first load:

```
[feed] DogPartyFollowQuest: worldRange 16->120, worldRangeHungry 15->120, storageRange 16->120, …
[scale] Moveset_DogCombatLeveling: expertiseCap 25->100, gainMult 1->1.6, damageWeight 0.01->0.33 (x1)
```

If `[scale]` never appears, the asset scan did not find the moveset — the mod says so out loud after 90 seconds rather than pretending it worked. If `[feed]` never appears for a variant, that variant is never entered, which is a different bug and a different fix.

## Honest limits

- **The threat axis is a measured no-op.** `Attribute_ThreatScore` (id 18) is absent on every creature in the game — dogs read 15, villagers 10, mobs 5 straight off their data sheets — so a multiplier on that attribute can never bind. `EnableThreatTuning` stays on because it is harmless and the log says what it did. Do not buy the mod for aggro control; making a pet pull is its own project.
- **Caves are not supported.** `WorldContextLevels` is `OUTDOOR / UNDERGROUND / STRUCTURE`; a cave is a world-context switch, not a doorway, so a dog cannot simply follow you in. Its own project.
- **Villagers now appear targetable,** and pet damage is multiplied. Vanilla dogs do not turn on settlers; if a dog ever takes a swing at a villager, that is a bug worth reporting.
- **`MaxDogs` counts a boxed pup twice.** The gate compares `hosted + penBoxes` against the cap, but a pup is both a hosted dog and a box, so a pen of 4 grown dogs with 2 pups reads as `6 dog(s) + 2 box(es)` = 8 and stops breeding at `MaxDogs = 8`. The direction is safe — a pen never overfills — but the effect is that the cap lands around 4 grown dogs plus 2 pups. Watch for this if you raise the cap for a big pack.
- **Weapon inheritance needs one swing** to know what you are holding (`WeaponFallbackDamage = 0`).

---

## AI disclosure

Plain English, because this is the one section where the voice would be a liability.

**The code and the prose were drafted with an AI agent.** The work is developer-led: direction, diagnosis of in-game behaviour, play-testing and every release decision are mine — Aelith, Aelith Creative. The agent wrote much of the code and documentation under that direction, and I reviewed and edited what shipped.

- **Tooling.** Nous Research Hermes agent (Sophia), running DeepSeek V4.1 Flash. Every build has recorded it in the assembly metadata since 0.4.1 — `AI_Assisted_Creation` and `AI_Model_Vendor2`; check with `strings -a WulfarAscendant.dll | grep AI_`.
- **What the AI produced.** C# source drafts across `src/` (Harmony patches, config bindings, diagnostic probes); log analysis used to form each diagnosis; drafts of this README, the CHANGELOG, the release notes and the mod page — all edited by me before release.
- **What the AI did not produce.** None of the findings. The seven `FSM_PetFindFood` variants, the `Petted` event wiring, the three failed damage gates and the moveset numbers all came from live sessions and log reads on my own install. No behaviour claim in this document is inferred from source code alone.
- **Development history.** Public commit history and per-version diffs: <https://github.com/TekWytch/wulfar-ascendant>. The private canon history, including the versions that failed, goes back further and can be produced on request.
- **Licence.** MIT — see `LICENSE`. Source: <https://github.com/TekWytch/wulfar-ascendant>.
