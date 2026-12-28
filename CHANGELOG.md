# Changelog

## 0.6.11 - 2026-12-28

Trough depth is off by default. The patches are still in the mod; the shipped trough is the game's own.

- **`KennelFoodStackSize` is now 1 and `KennelFoodFullStacks` false.** At those values `Plugin.Awake` installs no trough postfix at all, so there is nothing for the server to reject: ten slots, one item per slot, exactly as the game ships it.
- **A dog died, and the trough is the only thing that changed.** The only record is a death toast at login — no pet-death line in the server log, and nothing pet-related in the settlement event log's 40 events. That is not proof of cause, which is the point: the trough is not load-bearing for feeding (dogs also eat from nearby containers and from unskinned carcasses), so a change that cannot be cleared goes back off.
- **The server was rejecting the deeper trough anyway.** In one field session on a dedicated server: 63 `uncountable` rejections across roughly 1,300 container mutations, the server rolling the container state back each time. A deeper trough the server quietly undoes is worse than no deeper trough.
- **Updating from 0.6.9 or 0.6.10 does not restore the defaults.** BepInEx never rewrites a value already in the file, so `BepInEx/config/com.aelith.aska.wulfar_ascendant.cfg` keeps `KennelFoodStackSize = 20` and `KennelFoodFullStacks = true` after you drop in the new DLL. Set both by hand, or delete the cfg and let the mod write a fresh one.
- **Re-enabling is a config edit, not a rebuild** — but only on a server running the same patched build. Check that `grep -ac uncountable <server log>` reads 0 before trusting it.
- **`ReviveFraction` stays at 0.4** (from 0.6.9). Nothing else changes: no new UI, no hotkeys, nothing written to the save.

## 0.6.10 - 2026-12-28

One full stack per slot, using each food's own stack size.

- **The trough postfix now reads `ItemInfo.stackSize`** instead of a fixed number, so a slot holds however deep that food stacks in a backpack. Red meat holds 10, so a 10-slot kennel trough holds 100 food — field-confirmed 2026-12-28.
- **`KennelFoodFullStacks`** picks between that per-item depth and the fixed `KennelFoodStackSize` value from 0.6.9.
- **A hardcoded 20 was the wrong shape of answer twice over:** it is not the game's meat stack (red meat stacks 10), and the 20 that put 200 items in a trough in 0.6.9 came from overriding the item's own limit rather than respecting it. Other foods stack differently again.
- Ships off by default from 0.6.11 onward.

## 0.6.9 - 2026-12-27

Deeper kennel trough slots, and a revive fraction that means something.

- **`KennelFoodStackSize` (default 20 in this version)** raises the per-slot stack for the two kennel food containers only. Matching is by container-type name, so the 13 field and livestock troughs are untouched, and the patch never lowers a value a type already has.
- **Capacity stays 10.** Capacity is what the slot grid and interaction layout are drawn from; raising it would mean 200 slots on screen. Ten slots stay ten slots, each holding more.
- **`ReviveFraction` default 1.0 → 0.4:** a downed dog comes back at 40% of its pool instead of full.
- **Field-confirmed:** meat 10 → 20 per slot, 200 food in a kennel trough.
- Superseded by 0.6.10's per-item depth, and switched off entirely in 0.6.11.

## 0.6.6 - 2026-12-26

The pet probe learned the join key.

- **The probe logs the pet's name and world position.** `upid` turned out to be runtime-only on the save side, so name plus position is what actually pairs a logged pet with an entry in the save file.
- **The stale `BepInPlugin` version string is fixed** — it now tracks the assembly version instead of a hand-typed constant that had drifted.

## 0.6.4 - 2026-12-26

- **The pet probe reads the pet's own storage** instead of the kennel's owner list, so hosted and owned pets both report correctly.

## 0.6.3 - 2026-12-26

The last keybind is gone. The mod no longer reads the keyboard at all.

- **`[Audit] Key` is removed, and `KeyCode.BackQuote` with it.** The audit was the only thing in this
  mod that watched input; the mod now changes nothing the player sees or presses. Config files are
  fine, keys are not — a keybind is a permanent input surface (conflicts with other mods, controller
  paths, remapping, and a silent failure mode that looks exactly like "nothing to report").
- **`[Audit] IntervalSeconds` (default 0) replaces it.** The audit still runs once automatically as
  soon as a kennel and a dog both exist; set this to repeat the dump on a timer (minimum 10s, values
  below that are ignored). 0 keeps the old single-pass behaviour.
- **The per-keypress diagnostics are gone too** (`key seen: …`, the hotkey probe line). They existed
  only to prove the key was reaching the game.
- **Removing the key from an existing config is safe.** BepInEx leaves the orphaned `Key` line in
  place and ignores it; delete it by hand if you want a clean file.
- **Behaviour at defaults is unchanged.**

## 0.6.2 - 2026-12-26

A correction to how pet survival handles a dog that is already down, plus a configurable revive fraction.

- **A downed dog was read as a healthy one.** The floor branch took its percentage from vitality after the floor had been applied, so a pet at zero health logged `0 -> 195 of 195 (100%)` and came back at full. The ratio is now taken from health before the floor, and a pet genuinely at zero logs `REVIVE downed pet` instead of being passed off as a percentage.
- **`PetReviveFraction` (default 1.0).** What a downed dog returns with, as a share of its pool. 1.0 is what 0.6.1 and earlier did; lower it if a dog should come back diminished.
- **No balance change at defaults.** Same pools, same thresholds, same behaviour - except in the zero-health case that was wrong.
- **Known issues and open questions are now in the README,** including the fact that this fix has not yet been exercised in a live fight. That is deliberate: the version that ships should say what it has not proven.

## 0.6.1 - 2026-12-26

Packaging only - the plugin binary is unchanged except for its version string.

- **New icon.** The 0.6.0 icon was a placeholder drawn before the dogs were in the game. This is the mod in play: a pet cycle in the wild, which is what the version is about.
- **The README carries a screenshot now.** The death-cry gate is hard to describe and trivial to see, so the page shows it rather than explaining it again.
- **Nothing to reinstall for.** Same DLL behaviour, same config, same save. If you are already on 0.6.0 there is no reason to update.

## 0.6.0 - 2026-12-26

Petting a dog used to end in a scream. Not a whine - one of the six `Dog Cries (High Pitched Cry)` clips, the family a dog uses while it is being killed, so completing a pet cycle played a death cry.

- **Nothing in code chose that clip, so nothing in code could be edited to stop it.** The dog prefab wires the animator event `Petted` to that sound list, and the list happens to be the death-cry list. The event name is the only handle on the wiring, so the fix stands where the sounds are actually played: a gate on the four `AnimatorEventPlaySounds.SoundEvent` play methods that reads the triggering event and lets `Petted` through at zero.
- **The clips were never touched, which is the point.** A dog that genuinely goes down still cries, because dying fires a different event name. Villagers pet the same dog prefab, so they pass through the same gate.
- **Evidence, with a control.** `animator event "Petted" -> Dog Cries (High Pitched Cry) 1, 2, 3, 4, 5, 6  (muted)`, and in the same session `Bite -> aska_bite1...`, `Eat -> dog_eat1...` and `Foley -> aska_leather_foley1...` each logged their own clip lists and played normally. Silence on its own would have been indistinguishable from a gate that never fired.
- **`MuteEventNames` exists so a game patch cannot silently un-mute this.** If the developers rename the event, the mute stops finding its target and nothing would look wrong. `LogSoundEvents` prints the real name of every animator event with the clips it would play and whether it was muted, so re-discovery is one pet away. Both probes ship off; they were the instrument that found this, not a feature.
- **`[Petting] MuteCompleteSound` ships `true`.** A screaming dog is nobody's design choice. Set it false for vanilla behaviour - the patch stays installed and simply stops acting, so the two states are one line apart.

- **Creator credit and assembly metadata changed after the first 0.6.0 builds.** The author credit is Aelith, of Aelith Creative. That name replaced a legal name in the page, the README, the changelog and the assembly metadata, so binaries built before this change hash differently from the published ones. Behaviour is identical - the diff is strings and comments only.

One wall, recorded: resolving the prefab's clip binding offline is not possible. UnityPy loads ASKA's `.assets` but cannot build typetrees without the assemblies mapped, so the answer had to come from the live game's own log. Nothing in feeding, scaling, survival, damage, inheritance or breeding changed in this release.

## 0.5.7 - 2026-12-26

Breeding stops being a promise and becomes a log you can read. Two pups were born in a live save across two sessions, both spawned, both survived a save and reload, and both came out wearing a coat blended from their parents. Versions 0.4.2 through 0.5.6 were test builds and were never published; this is the state they arrived at.

- **The coat is inherited.** Parent colours are averaged, drifted by `CoatJitter` and occasionally thrown by `CoatMutationChance`, and the result is written onto the pup's dog-box item before the kennel ever sees it — colour lives on the box as a single 0-1 float, so this is the only point where it can be set. Verified end to end: `coat: inherited 0.72+0.84 -> 0.73 (drift -0.06); box reads 0.73`, and the spawned dog sampled back at `coat 0.73`. This is an addition, not a vanilla rule; the base game has no breeding at all.
- **A pup's save record is the box, not the dog.** In a save holding six dogs, the pet table carried four records — the four adults — while both pups persisted as boxes in the kennel's container and re-spawned on load. If a pup looks absent for the first moments after a reload, that is loading order, not a lost animal.
- **`[Audit]` now says where the pups are.** While any dog is immature, one line every twenty seconds gives its world position, distance from its host kennel, normalised age and coat. `pups: 2 immature dog(s) in world; pen box container holds 2 box(es)` is the line that separated "a pup you cannot see" from "a pup that is not there".
- **The audit reports pen contents as a delta.** `pen boxes 1->2` in the change line, so a queued pup, a deposited pup and a duplicated box are three different readings instead of one guess.
- **The manual audit key is honest about itself.** Every keypress logs what the keyboard actually delivered (`key seen: W (audit key configured: BackQuote)`), because a hotkey that never fires looks identical to a clean bill of health.
- **`Radius` documented as `20`, not `0`.** The default was always 20 m; the README had drifted. `MaxRoam`, `InheritCoat`, `CoatJitter` and `CoatMutationChance` are documented with it.

- **A pup growing up is now watched end to end.** The audit held `pups: 2 ... holds 2 box(es)` for a whole session, then read `pups: 1 ... holds 1 box(es)` on the first pass after the release: the matured pup retired its own box and left the other pup's alone. The save's pet table went from four records to five, and the new record carries `upid 0.0000` — the colour written onto that box before it was ever opened — so growing up does not lose the coat. The freed slot refilled fifteen seconds later: `coat: inherited 0.84+0.00 -> 0.42`.
- **Known arithmetic, documented not hidden:** `MaxDogs` counts a boxed pup twice (a pup is both a hosted dog and its box), so four grown dogs with two pups reads `6 dog(s) + 2 box(es)` against a cap of 8 and pauses breeding until one matures. Safe direction, lower effective limit. A corrected count is the first item for 0.5.8.

`[Breeding] Enabled` still ships `false`. The loop is verified; your pen becoming a puppy factory without you asking is a different question, so it stays opt-in.

## 0.4.1 - 2026-12-25

Baseline release. Everything below is verified in a play-test log, not just compiled: dogs fight for a reason, hit properly, and do not starve.

- **Dogs hit like dogs.** `Moveset_DogCombatLeveling` is driven at load: gain 1 -> 1.6, damage weight 0.01 -> 0.33, base unarmed 2 -> 8, cap curve doubled. A dog that levels now actually hurts.
- **Dogs do not starve in the field.** The follow quest searched 16 m for food; it now searches 120 m, and keeps going while hungry. Idle quest 80 -> 120 m. A dog out hunting with you can feed itself.
- **Dogs mean something.** Threat and per-dog vitality are logged, so a problem is readable instead of guessed. Vitality 50 -> 195/340 observed across three dogs, strength to 25, hunger recovering after a meal. The threat *multiplier* is a measured no-op and says so in the log: no creature in the game carries attribute 18, so it cannot bind.
- **The diagnostics go quiet.** `[Threat] EnableTargetProbe` and `[Audit] Enabled` now default to `false`. The target probe alone wrote ~2,000 lines in an eight-hour session, which is noise for anyone who is not chasing an aggro question. Both stay read-only; turn them on when you need them.
- **Breeding is in the box but off by default.** `[Breeding] Enabled = false`. The loop is complete (two grown dogs of the kennel, cap, food, cooldown) but it has never seen a real dog box, and this release will not gamble your pen on that. Turn it on to test it; the first box you put in a kennel teaches the mod the species it should breed.

Turn it on only if you are willing to read a log line - every decision prints once with its reason.

## 0.4.0 - 2026-12-25

Procreation. Your dogs now raise a litter instead of waiting for you to carry one home in a box.

Valheim's rule, and not by preference: ASKA keeps sex only on the dog-box *item*, so a dog walking around the pen has no readable sex at all. "Two grown dogs of this kennel, in range" is therefore the only predicate the game's own data can support, and it is a good one - it needs nothing but the dogs you already have.

The pup is minted as a dog box, flagged immature, and handed to the kennel, so the game spawns and saves it through its normal path. No custom save format, no risk to an existing pen.

Gates, so a pen is a project and not a puppy tap: two grown dogs assigned to *that* kennel within its own premise range, a cap of 8 dogs (pups count, as eggs do), a feeder holding food, and a 20-minute cooldown. Every decision is logged once, with the reason, including `no dog-box species known yet` on a kennel that has never held a box - it will not guess a species and will not spawn blind.

Released adults are the interesting case: the pen empties itself as dogs mature, so assignment is tracked three ways and the durable networked kennel id wins.

Config lives in `[Breeding]`; `Enabled = false` stops the loop without uninstalling anything.

## 0.3.6 - 2026-12-25

Identity, so a fight can be attributed to one dog.

Three dogs in the same save all log as `Dog(Clone)` - the Unity object name - which turned "which dog fought?" into a session of inference after the first 0.3.5 test. Every pet carries its own name, so `[survive]` now stamps `name [pointer prof <DogCombat>]` and the damage-attribution lines resolve the same name via `Creature.GetName()` -> `_customName` -> `_nameId`.

No behaviour change: same hide, same floor, same threat experiment (still off).

## 0.3.5 - 2026-12-25

The Beastmaster build. The bite stays exactly as it was; what changes is that the pet can now afford to take one, and that no dog has to fight with a pool that maths it out of existence.

Measured first, over six combat sessions (the game's own Combat Log, which records the RECEIVER - our own `TakeDamage` instrument cannot see pet-side damage at all): the dog lands 73.1 a bite and eats 21.55 a hit. A typical fight costs it 13% of a 195 pool; a den pull cost 53% in one 20-minute session. And of three dogs, one carries 100 vitality while its siblings carry 195 - a 100 pool does not survive the pull the others walk away from at 47%.

**Added - `[DogSurvival] IncomingDamageMultiplier` (0.7)**: a flat multiplier on damage a PET receives. Applied in the mod's own damage prefix, deliberately independent of the host-armour read, because that read returned nothing for whole sessions and the armour path returned early every time it did. At 0.7 the same fights cost 8% and 37% - the dog comes out of a den bloodied instead of dead. Players and mobs are untouched: the receiver must resolve to a `Pet`.

**Added - `[DogSurvival] VitalityFloor` (195)**: any pet below the floor has `Attribute_Vitality` (id 10) raised to it as an ADD modifier - never `SetValue`, so buffs already on the dog survive - and its current health is rescaled to the *same percentage it had before*, so this is a bigger pool, not a free heal.

**Added - `[DogSurvival] PetThreatScore` (OFF, experimental)**: creates `Attribute_ThreatScore` (id 18) via `AttributeManager.AddAttribute`. It ships off because the evidence says it cannot work: attribute 18 is absent from every creature in the game, dogs already read `ThreatScore` 15 against mobs at 5, and a multiplier over a missing attribute is a permanent no-op. It stays because `AddAttribute` is the one route nobody has tested, and the log line answers it permanently - `ThreatScore UNCHANGED` closes the aggro axis.

**Verified**: the load line now states `hide x0.7, vitality floor 195, pet threat experiment off`, so the running values are in the log rather than inferred from the cfg file.

**Unchanged**: damage weight 0.33, pet damage multiplier, all kennel/food/decomposition fixes. Nothing here touches the player's own damage, mob damage, or friendly fire.

## 0.2.5 — 2026-12-24

A read-only probe for the "should a pet snap back to its owner on login?" question. Nothing in the shipped assemblies answers it — the interop build is field-offset stubs, so the behaviour cannot be read out of the code — so it gets measured instead of guessed.

On the first sighting of a player, the probe samples the companion every 2s for 30s and prints distance, distance moved per sample, `TryGetHostPosition`, `TryGetHostKennel` and `IsHostile`; at two minutes it prints an explicit verdict:
- closed >15m: vanilla already brings the pet home (walking or warping) and a recall feature would be redundant
- moved >25m but closed <15m: it is wandering, not pathing, and a walk-back gate is justified
- barely moved: vanilla leaves it where it was, so a recall feature is the fix

It writes nothing to the game: no teleports, no quest edits, no position writes. Safe to leave in.
## 0.2.4 — 2026-12-24

The wolves settled it: the receiver fix works, the armour reader did not. Two hits landed on the dog and both logged `took a hit with no armour reduction (host armour unreadable)` — so damage that reaches a pet resolves to that pet correctly, and the only broken link was the stat lookup.

The cause was the path, not the id. `124` is right: it is `Attribute_Armor` in `data/attribute-map.json`, extracted from the game's own `AttributeConfig` assets. But `AttributeManager` is **not** a component of the Creature's own GameObject, and `GetAttributeManager()` / `Attributes` are members of `Creature` — while `PlayerCharacter` is not a Creature at all, it owns one. The old lookup asked the component for a manager directly and got nothing.

- Armour is now read through `Creature.GetAttributeManager()` (falling back to `Attributes`), resolving the owning `Creature` when handed a `PlayerCharacter`, and only then falling back to a hierarchy search.
- If `pet.host` cannot supply it, the mod uses the player character it has actually seen deal damage. A companion is never without an owner just because the game never populated `host`.
- `HasAttribute` is consulted before `GetAttribute`, so "no such attribute" is distinguishable from "attribute is zero".
- **One-shot attribute dump.** The first time armour cannot be read, the log prints up to 24 `id name = value` lines from the manager that was actually found, named via `Property.NameToString`. No more inferring ids from json and guessing whether a silent failure means a wrong id or a wrong path.
- Measurement no longer latches onto non-damaging actions: skinning a carcass carries an equipped item but zero base/bonus/result, and the iron skinning knife had overwritten a real bone-arrow reading of 1.65 with 2.55. A hit must populate at least one damage field to be measured.
## 0.2.3 — 2026-12-24

First fight on 0.2.2 and the weapon half works: a bone-arrow shot measured `weapon=Item_Arrows_WoodArrowsBone[5.00-6.00]` → 5.50 → **+1.65** on every bite, and the dog's base went `5.00 × 2.5 + 1.65 = 14.15` exactly as designed. Two things the log then caught:

- **The dog's skinning was being scaled as combat.** Butchering a carcass arrives at the same damage hook flagged `IgnoreHarvestTool|Harvest`, so a ×2.5 combat multiplier turned a 10.00 harvest hit into 25.00. A harvest tool now opts out entirely — a bite bonus has no business riding a butcher's knife.
- **The new diagnostics named the wrong object.** The bite line printed `-> null` because it named `damageReceiver` (always null) instead of the receiver actually resolved from `__instance`, and the swing line printed `on GameObject` when the actor's root object happens to be *named* "GameObject". Both now print runtime type plus name, and walk to the nearest named parent when the root is generic.

Armour inheritance is still unproven — the dog has not been hit in any logged fight. Its resolver is now correct, but "no line in the log" cannot distinguish a broken resolver from an untouched dog.
## 0.2.2 — 2026-12-24

The probes came back, and they say the fault was mine, twice over.

- **The weapon number was never in `baseDamage`.** A walk with the hound and a second round on foot through the Draugr logged every one of your own swings at `base 0.00, bonus 3.85`. Whatever carries a weapon's damage in this game, it is not that field. 0.2.1 fixed the *detection* and pointed it at an empty number, so bites still read `+0.00 weapon` — the fix was correct and useless.
- **It is in `DamageData.weapon`.** Every damage event carries the `WeaponizedItem` that delivered it, and its `WeaponInfo.damageValues` is the item's own roll range. Inheritance now reads the midpoint of that range. This is item truth: it does not depend on any event field being filled before the event is handed over, so it cannot quietly read zero the way `baseDamage` did.
- **Ordered fallback, one line of proof.** `weapon range` → `result` (what the hit actually resolved to) → `baseDamage + attributeBonus` (a swing with no item). Whichever source was used is printed once, with the raw fields beside it, so the next log says which one carried the number.
- **`damageReceiver` is null. Always.** Three probe lines and a whole fight agreed: receiver `null`, dealer `Draugar_Basher`, on every event. The armour prefix now takes Harmony's `__instance` — the object whose `TakeDamage` we are actually patched into — and treats the damage-event receiver as a fallback only. Pet armour inheritance can now resolve at all.
- Version bumped; the banner had been lying about it since 0.2.0.

## 0.2.1 — 2026-12-24

The reckoning, and it is a short one: one of my levers was bolted to nothing.

- **Weapon inheritance never measured anything.** 0.2.0 asked the damage event *"did this come from the player?"* with `damageDealer is PlayerCharacter`. `damageDealer` is an interface proxy, not the component, so that cast returned false on every call and the cached weapon damage stayed at zero — a whole Draugr fight logged `+0.00 weapon` on every bite. Detection now resolves through the dealer's `gameObject` and searches the hierarchy, which is the path pet detection already used.
- **The flat multiplier was never in question.** Same fight, same log: dog base damage 5.00 → 12.50 with live hits of 33–40. That half of 0.2.0 worked.
- **The armour side was silent, and silence is not a verdict.** Not one `[inherit]` line appeared, which cannot tell "the receiver never resolved to a pet" apart from "the prefix never ran" — and those need different fixes. One-shot probes (three lines each, then quiet) now name the dealer and the receiver the game actually hands to the damage pipeline.
- Version bumped so a log can never be mistaken for the 0.2.0 build that produced the bad numbers.

## 0.2.0 — 2026-12-24

Stat inheritance: the dog now scales with the owner's gear, the way a WoW hunter pet does, instead of being a fixed number that falls behind every hour you play.

- **`[Inheritance]` weapon damage (A).** Your equipped weapon's damage is read from your *own last swing* — when you hit something, `DamageData.baseDamage` on that event is exactly the weapon in your hands. That value is cached and `WeaponInheritFraction` (0.30) of it is added to every pet bite as a flat bonus, capped at `WeaponInheritCap` (15). No inventory walking, no item-table guessing, and it tracks the weapon you actually swapped to. Weapons measure 4-5 (flimsy club) to 16-18 (Draugar greatsword), so the bonus grows from about +1.2 to +5.0 across a playthrough.
- **`[Inheritance]` armour (B).** The pet inherits `ArmorInheritFraction` (30%) of your `Attribute_Armor` total — leather is ~10 a piece, plate 60-80, so a full kit is low hundreds — and that becomes real damage reduction on hits the pet takes. Reduction is `inherited / (inherited + ArmorMitigationK)` capped at `ArmorMitigationCap` (0.6).
- **The armour reduction is applied in this mod, not by writing the attribute onto the pet.** ASKA's native mitigation path is not verifiable from the decompile, so the mod scales incoming damage at the damage event where the result is inspectable and the numbers are logged.
- **Read-only by construction on the player side.** `ObservePlayerHit` only reads. The reduction prefix acts solely when the *receiver* resolves to a `Pet`; player health and mob health are never touched.
- **First-run logging.** `LogFirstNApplications` (6) logs the weapon damage observed and each reduction with the host armour it was computed from, so a single fight shows whether your armour total is being read sanely.

## 0.1.4 — 2026-12-24

The 0.1.3 damage lever was measured in a wolf den and did not do what it claimed. This replaces it with one that does.

- **`BaseUnarmedDamage` was inert.** 0.1.3 predicted ~5.6 a bite from an in-memory rewrite of `Moveset_DogCombatLeveling`. The logged damage came back as a flat `5.00`, `5.00`, `5.00` — `(baseDamage 5.00 + attributeBonus 0.00) x damageMultiplier`. A `Dog(Clone)` does not read that asset field, so the rewrite never reached the runtime dog. Left in place (harmless), but do not tune with it.
- **`DamageAttributeWeight`, `ExpertiseGainMultiplier`, `DamageCurveScale` and `ExpertiseCap` are inert too.** `attributeBonus` is pinned at `0.00` on every pet hit, so the whole expertise half of the rewrite contributes nothing. A pet's damage is flat for its entire life. These settings are kept only so the intent is documented; they are not levers.
- **New `[Damage]` section, and `PetDamageMultiplier` is the real lever.** `ApplyPetDamageScaling` (default on) scales damage at the damage event itself — a Harmony prefix on every `TakeDamage(DamageData)`, scaling `baseDamage`, `attributeBonus` and `result` together when the dealer resolves to a `Pet`. `PetDamageMultiplier` defaults to **2.5**, taking a bite from 5.00 to ~12.5 against a player's measured 17.9-25.3.
- Damage a pet **takes**, and friendly fire onto the player, are never touched. Override chains that deliver one payload twice per frame are guarded; healing is skipped; the prefix fails open.
- **`AttributeWeights`/`0.33`-type tuning from earlier configs is now pointless** — if you edited those expecting a change, expect none.

## 0.1.3 — 2026-12-24

Fixes a regression 0.1.2 introduced, found when a dog died to three skeletons.

- **`ExpertiseCap` default 100 -> -1 (leave vanilla 25). Raising it made dogs weaker, not stronger.** `expertiseCapMultiplierCurve` is normalised on `expertise / cap`: vanilla keys run 0.35 -> 2.0 across x=0..1, and the *only* thing separating a dog from a sword here is the denominator. At 19.5 expertise a dog read x=0.78 (multiplier ~1.64) at cap 25 but x=0.195 (multiplier ~0.67) at cap 100. 0.1.2 therefore cut a dog's damage roughly 2.4x in exactly the early game where it was already weakest. If you have a cfg from 0.1.2, set `ExpertiseCap = -1`.
- **New `BaseUnarmedDamage` (default 8.0) — the lever that actually mattered.** The dog's `baseUnarmedDamage` is 2.0 against a sword's 12.5. No amount of proficiency tuning rescues a 2.0 base: even a perfect multiplier leaves it swinging a sixth of a player hit, which is why a companion could not kill one skeleton and died to three. 8.0 gives ~5.6 a bite with no expertise and ~32 at full, against skeletons that land 17-18 on the player.
- **`DamageCurveScale` default -1 -> 2.0.** Doubles the curve so the dog's ceiling matches a sword's 4.02 instead of stopping at half of it.
- Unchanged: `ExpertiseGainMultiplier` 1.6, `DamageAttributeWeight` 0.33.

## 0.1.2 — 2026-12-24

Diagnostics correctness. No gameplay behaviour changes.

- **Pet attribution was blind in 0.1.1, and this fixes it.** `DamageData.damageDealer` is typed `IDamageDealer`, and the interop layer returns an interface proxy for it. An interface proxy is not a `Component`, so `is Component` was always false and *every* pet event fell through to the unattributed bucket - a session produced zero `[dmg]` lines. Participants now resolve via `TryCast` and log as `pet:`, `pet-part[...]`, `char:` or `comp[...]`.
- Pet identity is logged as `name#instanceId`. Every dog shares the prefab name `Dog(Clone)`, so a drop from expertise 31.7 to 1.8 could not be told apart from a second dog spawning.
- `[dmg]` logs `t = exp/cap` and the game's own `curve` evaluated there, plus `w` (weight), so the damage shape is read off one line instead of inferred from three.
- Unfiltered fallback sample raised 20 → 40 events.

## 0.1.1 — 2026-12-24

Measurement only — no gameplay behaviour changes from 0.1.0.

- **Diagnostics probe (read-only):** `LogDamage` logs every damage event involving a pet with `baseDamage`, `attributeBonus`, `damageMultiplier`, `result` and that pet's live expertise, so the damage-versus-expertise formula can be identified from numbers instead of feel. It also dumps the dog moveset *as the game loaded it*, which proves the rewrite against the live asset rather than against our intent.
- `LogDogStats` logs expertise and dog-combat proficiency whenever a value moves — the check that the expertise cap increase actually reaches play.
- Patches both `Character.TakeDamage` and `PlayerCharacter.TakeDamage` (the override does not chain to the base, so players would otherwise log nothing).
- Writes nothing to attributes, assets or save data. Both levers default off.

## 0.1.0 — 2026-12-23

First build. Not yet played in a live world.

- **Feeding:** normalise all seven `FSM_PetFindFood` variants on state enter — widen world and storage search ranges, raise container decomposition depth from 0 to 100, force both search sources on, clear the kennel-premise restriction and allow leaving the kennel while suffering. Fixes the `DogPartyFollowQuest` profile, whose hungry search radius (15 m) was *smaller* than its normal one (16 m).
- **Dogs:** rewrite `Moveset_DogCombatLeveling` in memory — expertise cap 25 to 100, gain 1.0 to 1.6, damage weight 0.01 to 0.33, optional damage-curve rescale.
- **Diagnostics:** one log line per FSM variant showing exactly what was rewritten, and a loud warning if the dog moveset is not found within 90 seconds.
- No starvation suppression, and `_OnHungerChanged` is deliberately untouched so it does not collide with the other dog mods.
