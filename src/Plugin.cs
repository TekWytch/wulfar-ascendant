using System;
using BepInEx;
using Il2CppInterop.Runtime.Injection;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace Aelith.WulfarAscendant;

[BepInPlugin(Guid, Name, Version)]
public class Plugin : BasePlugin
{
    public const string Guid = "com.aelith.aska.wulfar_ascendant";
    public const string Name = "Wulfar Ascendant";
    // Must stay in step with <Version> in the csproj. It has drifted before (0.4.1 const shipping
    // inside a 0.5.x build), which makes every log line lie about what is actually running, so the
    // load banner now prints the assembly version too and warns when the two disagree.
    public const string Version = "0.6.11";   // MUST match <Version> in WulfarAscendant.csproj -
                                             // BepInEx logs THIS string, not the assembly version, so a
                                             // csproj-only bump leaves the banner stale (cost us a
                                             // "which build actually loaded?" round trip on 0.6.4).

    internal static ManualLogSource L;
    internal static Harmony Harmony;

    public override void Load()
    {
        L = Log;
        Cfg.Init(Config);

        Harmony = new Harmony(Guid);
        PetDamage.Install(Harmony);
        PettingAudio.Install(Harmony);
        Harmony.PatchAll(typeof(FeedFix));

        // Deeper kennel trough slots (KennelFood.cs). Installed when full-stack mode is on OR a fixed
        // depth is configured, so turning both off leaves no postfix installed at all.
        if (Cfg.KennelFoodFullStacks.Value || Cfg.KennelFoodStackSize.Value > 1)
        {
            try
            {
                Harmony.PatchAll(typeof(TroughStackByClass));
                Harmony.PatchAll(typeof(TroughStackByItem));
                L.LogInfo($"[food] kennel trough slots: " +
                          (Cfg.KennelFoodFullStacks.Value
                              ? "one full stack per slot (the item's own stackSize, e.g. 10 red meat)"
                              : $"{Cfg.KennelFoodStackSize.Value} per slot") +
                          $" ({Cfg.KennelFoodTypes.Value}) - slot count untouched");
            }
            catch (Exception e)
            {
                L.LogWarning($"[food] could not patch trough stack size ({e.GetType().Name}: {e.Message}); " +
                             "troughs stay at vanilla depth.");
            }
        }
        Harmony.PatchAll(typeof(DamageProbeCharacter));
        Harmony.PatchAll(typeof(DamageProbePlayer));

        // Read-only measurement harness (Diagnostics.cs). Registered unconditionally so the
        // damage postfixes are alive the moment a fight starts; the levers default to off, so it
        // costs one Update() call per frame and logs nothing until switched on.
        try
        {
            ClassInjector.RegisterTypeInIl2Cpp<DogProbe>();
            AddComponent<DogProbe>();
        }
        catch (Exception e)
        {
            L.LogWarning($"[probe] could not start probe ({e.GetType().Name}: {e.Message}); " +
                         "damage logging will be unavailable this session.");
        }

        // Read-only login probe. PARKED: pet recall is a luxury, not function, so it stays off unless
        // explicitly enabled while we work the damage/armour/threat axes.
        if (Cfg.EnableLoginProbe.Value)
        {
            try
            {
                ClassInjector.RegisterTypeInIl2Cpp<LoginProbe>();
                AddComponent<LoginProbe>();
            }
            catch (Exception e)
            {
                L.LogWarning($"[login] could not start follow probe ({e.GetType().Name}: {e.Message}).");
            }
        }

        // Read-only kennel/dog reconnaissance for the next pillars (training, growth, breeding).
        // Registered unconditionally so it is available the moment a kennel exists; the auto pass
        // fires once, and the key can be pressed for another. Reads only, writes nothing.
        try
        {
            ClassInjector.RegisterTypeInIl2Cpp<KennelAudit>();
            AddComponent<KennelAudit>();
        }
        catch (Exception e)
        {
            L.LogWarning($"[audit] could not start kennel audit ({e.GetType().Name}: {e.Message}).");
        }

        // Pillar 3: procreation. The two patches below are what teach the driver a kennel's species and
        // its networked id; they are cheap and stay installed even when breeding is off, because the
        // "[breed] box into ..." line is the data we are waiting on when a caged pup arrives.
        try { Harmony.PatchAll(typeof(PatchAddHostedPet)); }
        catch (Exception e) { L.LogWarning($"[breed] AddHostedPet patch failed ({e.GetType().Name}): {e.Message}"); }
        try { Harmony.PatchAll(typeof(PatchAddDogBox)); }
        catch (Exception e) { L.LogWarning($"[breed] _AddDogBox patch failed ({e.GetType().Name}): {e.Message}"); }

        try
        {
            ClassInjector.RegisterTypeInIl2Cpp<BreedingDriver>();
            AddComponent<BreedingDriver>();
        }
        catch (Exception e)
        {
            L.LogWarning($"[breed] could not start breeding driver ({e.GetType().Name}: {e.Message}).");
        }

        // Threat axis: gives the dog a threat score worth selecting, so it can hold a target.
        if (Cfg.ThreatTuningEnabled.Value)
        {
            try
            {
                ClassInjector.RegisterTypeInIl2Cpp<ThreatDriver>();
                AddComponent<ThreatDriver>();
            }
            catch (Exception e)
            {
                L.LogWarning($"[tune] could not start threat driver ({e.GetType().Name}: {e.Message}).");
            }
        }

        if (Cfg.ApplyDogScaling.Value)
        {
            try
            {
                // Mandatory: AddComponent throws for a managed type IL2CPP has never seen.
                ClassInjector.RegisterTypeInIl2Cpp<ScalingDriver>();
                AddComponent<ScalingDriver>();
            }
            catch (Exception e)
            {
                L.LogWarning($"[scale] could not start driver ({e.GetType().Name}: {e.Message}); " +
                             "running a one-shot scan instead.");
                PetScaling.TryApply();
            }
        }

        string asm = "?";
        try { asm = typeof(Plugin).Assembly.GetName().Version.ToString(); } catch { }
        L.LogInfo($"{Name} {Version} loaded (assembly {asm}).");
        if (!asm.StartsWith(Version))
            L.LogWarning($"{Name}: banner says {Version} but the assembly is {asm} - the const and "
                         + "the csproj have drifted, so treat the banner as wrong until they match.");
        L.LogInfo($"  feeding fix: {(Cfg.FixEnabled.Value ? "ON" : "OFF")}  " +
                  $"world {Cfg.WorldRange.Value:0}m/{Cfg.WorldRangeStarving.Value:0}m  " +
                  $"storage {Cfg.StorageRange.Value:0}m/{Cfg.StorageRangeStarving.Value:0}m  " +
                  $"depth {Cfg.DecompositionDepth.Value}  " +
                  $"relax kennel: {Cfg.RelaxKennelRestrictions.Value}");
        L.LogInfo("  no starvation suppression: this mod fixes whether dogs can REACH food, " +
                  "it does not hide the hunger system.");
        L.LogInfo($"  inheritance: weapon {(Cfg.WeaponInheritEnabled.Value ? "ON" : "OFF")} " +
                  $"({Cfg.WeaponInheritFraction.Value:P0} of your measured hit, cap {Cfg.WeaponInheritCap.Value:0})  " +
                  $"armour {(Cfg.ArmorInheritEnabled.Value ? "ON" : "OFF")} " +
                  $"({Cfg.ArmorInheritFraction.Value:P0} of yours, K {Cfg.ArmorMitigationK.Value:0}, " +
                  $"cap {Cfg.ArmorMitigationCap.Value:P0})");
        L.LogInfo($"[survive] hide x{Cfg.PetIncomingMultiplier.Value:0.##} on pet damage taken  " +
                  $"vitality floor {Cfg.PetVitalityFloor.Value:0}  " +
                  $"pet threat experiment {(Cfg.PetThreatScore.Value > 0f ? $"ON ({Cfg.PetThreatScore.Value:0})" : "off")}");
    }
}

internal static class Cfg
{
    // ---- [Feeding] -------------------------------------------------------------------------
    internal static ConfigEntry<bool> FixEnabled;
    internal static ConfigEntry<float> WorldRange;
    internal static ConfigEntry<float> WorldRangeStarving;
    internal static ConfigEntry<float> StorageRange;
    internal static ConfigEntry<float> StorageRangeStarving;
    internal static ConfigEntry<int> DecompositionDepth;
    internal static ConfigEntry<bool> RelaxKennelRestrictions;
    internal static ConfigEntry<bool> ForceSearchSources;
    internal static ConfigEntry<int> VerboseInterventions;

    // ---- [Diagnostics] ---------------------------------------------------------------------
    internal static ConfigEntry<bool> LogEverySearch;
    internal static ConfigEntry<bool> LogDamage;
    internal static ConfigEntry<bool> LogDogStats;
    internal static ConfigEntry<float> DogStatsInterval;

    // ---- [Dogs] ----------------------------------------------------------------------------
    internal static ConfigEntry<bool> ApplyDogScaling;
    internal static ConfigEntry<float> DogExpertiseCap;
    internal static ConfigEntry<float> DogExpertiseGain;
    internal static ConfigEntry<float> DogDamageWeight;
    internal static ConfigEntry<float> DogCapCurveScale;
    internal static ConfigEntry<float> DogBaseUnarmed;

    // ---- [Damage] -------------------------------------------------------------------------
    internal static ConfigEntry<bool> ApplyPetDamage;
    internal static ConfigEntry<float> PetDamageMultiplier;
    internal static ConfigEntry<int> PetDamageLog;
    internal static ConfigEntry<int> TallyEvery;

    // ---- [Inheritance] --------------------------------------------------------------------
    internal static ConfigEntry<bool> WeaponInheritEnabled;
    internal static ConfigEntry<float> WeaponInheritFraction;
    internal static ConfigEntry<float> WeaponInheritCap;
    internal static ConfigEntry<float> WeaponFallbackDamage;
    internal static ConfigEntry<bool> ArmorInheritEnabled;
    internal static ConfigEntry<float> PetIncomingMultiplier;
    internal static ConfigEntry<float> PetVitalityFloor;
    internal static ConfigEntry<float> PetReviveFraction;
    internal static ConfigEntry<float> PetThreatScore;
    internal static ConfigEntry<float> ArmorInheritFraction;
    internal static ConfigEntry<float> ArmorMitigationK;
    internal static ConfigEntry<float> ArmorMitigationCap;
    internal static ConfigEntry<int> InheritLog;

    // ---- [Feeding] trough depth ------------------------------------------------------------
    internal static ConfigEntry<int> KennelFoodStackSize;
    internal static ConfigEntry<bool> KennelFoodFullStacks;
    internal static ConfigEntry<string> KennelFoodTypes;

    // ---- [Threat] --------------------------------------------------------------------------
    internal static ConfigEntry<bool> ThreatTuningEnabled;
    internal static ConfigEntry<float> DogThreatMultiplier;
    internal static ConfigEntry<bool> EnableTargetProbe;

    // ---- [Breeding] ------------------------------------------------------------------------
    internal static ConfigEntry<bool> BreedEnabled;
    internal static ConfigEntry<float> BreedInterval;
    internal static ConfigEntry<float> BreedRadius;
    internal static ConfigEntry<float> BreedRoam;
    internal static ConfigEntry<int> BreedCap;
    internal static ConfigEntry<float> BreedMilitiaRatio;
    internal static ConfigEntry<int> BreedMilitiaMin;
    internal static ConfigEntry<int> BreedMilitiaMax;
    internal static ConfigEntry<float> BreedCooldown;
    internal static ConfigEntry<bool> BreedRequireFood;
    internal static ConfigEntry<int> BreedMinFood;
    internal static ConfigEntry<bool> BreedRandomColor;
    internal static ConfigEntry<bool> BreedInheritCoat;
    internal static ConfigEntry<float> BreedCoatJitter;
    internal static ConfigEntry<float> BreedCoatMutation;

    // ---- [Dev] -----------------------------------------------------------------------------
    internal static ConfigEntry<bool> EnableLoginProbe;
    internal static ConfigEntry<bool> ProbePetIdentity;

    // ---- [Petting] -------------------------------------------------------------------------
    internal static ConfigEntry<bool> PetMuteComplete;
    internal static ConfigEntry<string> PetMuteEvents;
    internal static ConfigEntry<bool> PetLogSoundEvents;
    internal static ConfigEntry<bool> PetLogOneShots;

    // ---- [Audit] ---------------------------------------------------------------------------
    internal static ConfigEntry<bool> AuditEnabled;
    internal static ConfigEntry<bool> AuditChangeAlerts;
    internal static ConfigEntry<float> AuditIntervalSeconds;

    internal static void Init(ConfigFile c)
    {
        const string feed = "Feeding";
        const string diag = "Diagnostics";

        FixEnabled = c.Bind(feed, "FixFoodSearch", true,
            "Rework the pet food search so a hungry dog can actually reach food it can see. " +
            "Off = vanilla behaviour untouched (still logs).");

        WorldRange = c.Bind(feed, "WorldSearchRange", 120f,
            "Metres a pet searches for food dropped in the world (vanilla is 15-16m, 80m for " +
            "idle dogs). Only ever widens - never narrows a bigger vanilla value.");

        WorldRangeStarving = c.Bind(feed, "WorldSearchRangeStarving", 200f,
            "Same, while the pet is actually starving. Must be >= WorldSearchRange.");

        StorageRange = c.Bind(feed, "StorageSearchRange", 120f,
            "Metres a pet searches food containers for food (vanilla 15-16m). Negative = leave " +
            "the asset value alone, including vanilla's -1 (unlimited).");

        StorageRangeStarving = c.Bind(feed, "StorageSearchRangeStarving", 200f,
            "Same, while starving.");

        DecompositionDepth = c.Bind(feed, "ContainerDepth", 100,
            "How deep into nested containers a pet will look. Vanilla is 100 for idle dogs but " +
            "0 for dogs following the party, so food one container down is invisible to them.");

        RelaxKennelRestrictions = c.Bind(feed, "RelaxKennelRestrictions", true,
            "Clear 'onlySearchInsideKennelPremise' and set 'searchOutsideKennelsIfSuffering'. " +
            "Vanilla has 6 of 7 pet food searches refusing to leave the kennel even while " +
            "suffering - the main reason dogs starve beside a full feeder.");

        ForceSearchSources = c.Bind(feed, "ForceSearchSources", true,
            "Ensure both world items and storages are searched.");

        VerboseInterventions = c.Bind(feed, "LogFirstNInterventions", 5,
            "How many range rewrites to log in full detail at Info level (0 = none).");

        KennelFoodStackSize = c.Bind(feed, "KennelFoodStackSize", 1,
            "How many of ONE food item fit in a kennel trough slot. DEFAULT 1 = vanilla. " +
            "Do NOT raise this on a dedicated server that is not itself running this mod: the server " +
            "flags raw red meat as UNCOUNTABLE (stack depth 1) and rejects every deeper stack with " +
            "'Remote tried to change the count of ... that is uncountable', keeping 1 per slot while " +
            "the client shows a full trough - dogs then starve in front of apparently full food. " +
            "Retired as a default 2026-12-28 for exactly that reason. The slot COUNT is always left " +
            "at 10; only depth changes, so depth 20 x 10 slots = 200 items. Matched by container-type " +
            "name, never by capacity. 0 or 1 = vanilla behaviour.");

        KennelFoodFullStacks = c.Bind(feed, "KennelFoodFullStacks", false,
            "One FULL stack of whatever food you put in: each slot holds that item's own stackSize (red meat " +
            "stacks 10). Off (default) = vanilla. Only correct when the SERVER also runs this mod: a vanilla " +
            "server treats red meat as uncountable and silently rejects the deeper stacks. " +
            "With this on, KennelFoodStackSize is only the fallback for code paths that never name an item.");

        KennelFoodTypes = c.Bind(feed, "KennelFoodTypes", "Storage_SmallItems_DogFood",
            "Comma-separated ItemContainerType names whose slots get KennelFoodStackSize. Default is the " +
            "kennel trough only: the field troughs (Storage_SmallItems_FoodTrough, 13 users) are a " +
            "different asset and are deliberately not touched.");

        LogEverySearch = c.Bind(diag, "LogEverySearch", false,
            "Log one line per food search: pet, starving state, ranges used, and what changed.");

        LogDamage = c.Bind(diag, "LogDamage", false,
            "Log every damage event involving a pet: base damage, attribute bonus, multiplier, " +
            "result, plus that pet's live expertise and the current cap. Read-only - this is what " +
            "identifies the damage formula (see docs/DESIGN-pups-rebuild.md section 8).");

        LogDogStats = c.Bind(diag, "LogDogStats", false,
            "Log each pet's live expertise and dog combat proficiency, only when the value moves. " +
            "Set the dog to party mode and let it fight: if expertise climbs past 25 the cap " +
            "rewrite is real, not just applied.");

        DogStatsInterval = c.Bind(diag, "DogStatsIntervalSeconds", 5f,
            "How often LogDogStats sweeps for pets. Minimum 2 seconds.");

        const string dogs = "Dogs";

        ApplyDogScaling = c.Bind(dogs, "ApplyDogScaling", true,
            "Rewrite Moveset_DogCombatLeveling in memory so a dog actually scales. Vanilla gives " +
            "dogs 25 expertise cap, gain 1.0, 0.01 damage weight and a 0.35-start curve, against " +
            "100 / 1.6 / 0.33 / 1.0 for every player weapon.");

        DogExpertiseCap = c.Bind(dogs, "ExpertiseCap", -1f,
            "Dog combat expertise cap. LEAVE AT -1 (vanilla 25). The damage curve is normalised on " +
            "expertise/cap, so raising the cap dilutes the multiplier: a dog at 19 expertise reads " +
            "0.2 of the curve at cap 100 but 0.78 at cap 25. Raising it makes dogs WEAKER early. " +
            "Negative = leave vanilla.");

        DogExpertiseGain = c.Bind(dogs, "ExpertiseGainMultiplier", 1.6f,
            "How fast dog combat expertise accrues. Vanilla 1.0, player weapons 1.6. " +
            "Negative = leave vanilla.");

        DogDamageWeight = c.Bind(dogs, "DamageAttributeWeight", 0.33f,
            "Damage gained per point of dog combat proficiency. Vanilla 0.01, player weapons " +
            "0.33 (x3 for a sword). Negative = leave vanilla.");

        DogCapCurveScale = c.Bind(dogs, "DamageCurveScale", 2f,
            "Multiply the dog damage-per-expertise curve. Vanilla keys are 0.35 -> 2.0 where a " +
            "sword is 1.0 -> 4.02; 2.0 puts the dog ceiling level with a sword. " +
            "Negative = leave vanilla.");

        const string dmg = "Damage";

        ApplyPetDamage = c.Bind(dmg, "ApplyPetDamageScaling", true,
            "Scale damage a pet DEALS, at the damage event. This is the lever that works: the " +
            "moveset asset rewrite below writes fields the runtime Dog(Clone) does not read, so " +
            "BaseUnarmedDamage alone moved nothing (measured 5.00 a bite, not the predicted 5.6). " +
            "Damage a pet or the player TAKES is never touched, and friendly fire is excluded.");

        PetDamageMultiplier = c.Bind(dmg, "PetDamageMultiplier", 2.5f,
            "Multiplier on pet-dealt damage. Measured baseline: a dog lands 5.00 a bite and 6.00 " +
            "on the heavy swing, against 17.9-25.3 for a player with a weapon, so 2.5 puts a bite " +
            "at ~12.5 and the heavy at ~15 - roughly 60% of a player hit. 1.0 or below disables.");

        PetDamageLog = c.Bind(dmg, "LogFirstNScalings", 30,
            "How many scaled hits to log once, so a session can prove the multiplier is live " +
            "(0 = none). The postfix keeps its own budget, so this is per hit, not per line.");

        TallyEvery = c.Bind(dmg, "TallyEveryNHits", 8,
            "Print a running per-dog damage tally every N hits (0 = only on audit dumps). The tally " +
            "counts every hit regardless of the log budget above, so tuning numbers survive a long " +
            "fight instead of stopping after the first few swings.");

        DogBaseUnarmed = c.Bind(dogs, "BaseUnarmedDamage", 8f,
            "The dog's base damage per bite. Vanilla 2.0 against a sword's 12.5 - the single biggest " +
            "reason a dog cannot kill anything. 8.0 lands ~5.6 a bite with no expertise and ~32 at " +
            "full, which is a companion that can hold its own against skeletons without soloing a " +
            "draugr. Negative = leave vanilla.");

        // ---- [Inheritance] ----------------------------------------------------------------
        const string inh = "Inheritance";

        WeaponInheritEnabled = c.Bind(inh, "WeaponInheritEnabled", true,
            "The dog gains a flat damage bonus derived from YOUR equipped weapon, read off your " +
            "own last swing (so it always matches the weapon actually in hand). Off = dog damage " +
            "does not track your gear.");

        WeaponInheritFraction = c.Bind(inh, "WeaponInheritFraction", 0.30f,
            "Fraction of your measured weapon damage added to each pet bite. Weapons run 4-5 " +
            "(flimsy club) to 16-18 (Draugar greatsword), so 0.30 is +1.2 early and +5.0 late. " +
            "WoW's beast-master pets inherit a comparable slice of the hunter's attack power.");

        WeaponInheritCap = c.Bind(inh, "WeaponInheritCap", 15f,
            "Hard ceiling on that flat bonus, so a high-end weapon cannot snowball with " +
            "PetDamageMultiplier. 0 or below = uncapped.");

        WeaponFallbackDamage = c.Bind(inh, "WeaponFallbackDamage", 0f,
            "Weapon damage assumed before your first swing of the session. 0 = no bonus until you " +
            "have hit something (recommended: the cache fills on the first fight anyway).");

        ArmorInheritEnabled = c.Bind(inh, "ArmorInheritEnabled", true,
            "The dog inherits a slice of YOUR armour and takes less damage. Applied by this mod " +
            "at the damage event, not by writing the Armor attribute onto the pet - ASKA's native " +
            "mitigation is unverifiable from the decompile, so the reduction is ours and testable.");

        ArmorInheritFraction = c.Bind(inh, "ArmorInheritFraction", 0.30f,
            "Fraction of your total armour the dog counts as its own. Leather sits near 10 a " +
            "piece, plate 60-80, so a full kit is low hundreds; WoW uses 30% for hunter pets.");

        ArmorMitigationK = c.Bind(inh, "ArmorMitigationK", 150f,
            "The curve constant: reduction = inherited / (inherited + K). Lower K = armour matters " +
            "sooner. At K 150, 30 armour inherits to 9 and cuts ~6%; 200 armour inherits to 60 and " +
            "cuts ~29%. Raise it if the dog feels too tanky.");

        ArmorMitigationCap = c.Bind(inh, "ArmorMitigationCap", 0.6f,
            "Ceiling on that reduction, 0-1. 0.6 = the dog never takes less than 40% of a hit. " +
            "0 or below = uncapped (not recommended).");

        const string surv = "DogSurvival";

        PetIncomingMultiplier = c.Bind(surv, "IncomingDamageMultiplier", 0.7f,
            "Flat multiplier on damage a PET takes - the Beastmaster hide. Applied by this mod at " +
            "the damage event, independently of host armour, because the armour readout measured " +
            "unreadable and silently skipped whole sessions. Measured baseline: the dog takes " +
            "21.55 a hit, a typical fight costs it 13% of a 195 pool and a den pull 53%; at 0.7 " +
            "those become 8% and 37%, so it walks out of a den bloodied instead of dead. " +
            "1.0 disables. Does not touch player or mob damage.");

        PetVitalityFloor = c.Bind(surv, "VitalityFloor", 195f,
            "Minimum Attribute_Vitality (id 10) for any pet. Measured 2026-12-24: two dogs carry " +
            "195, one carries 100 - and 100 dies to a single den pull that the others survive at " +
            "47%. Applied as an ADD modifier (never SetValue, so existing buffs survive) and health " +
            "is rescaled to keep its current percentage, so this grants a bigger pool, not a heal. " +
            "0 disables.");

        PetReviveFraction = c.Bind(surv, "ReviveFraction", 0.4f,
            "Fraction of the NEW pool a DOWNED pet (health read as 0 when the floor is applied) is " +
            "revived to. 1.0 = full, which is what 0.6.1 and earlier did while logging it as a " +
            "misleading \"100%\"; 0 = leave it downed and let the game decide. Measured 2026-12-26 in " +
            "a Winter invasion: the old code took the ratio from the POST-floor state, where it is " +
            "always 1.0, so a 0-health dog was silently restored to a full 195 pool. It is now a " +
            "labelled policy (log reads REVIVE) instead of a heal disguised as a percentage. " +
            "DEFAULT 0.4 since 0.6.9 (Aelith, 2026-12-26): at 1.0 a downed dog came back at FULL " +
            "health, so no fight could ever cost a dog and even a blood moon had no stakes. 0.4 keeps " +
            "every offensive buff - the pack still hits at PetDamageMultiplier - and only makes a loss " +
            "cost recovery time. 1.0 restores the old behaviour.");

        PetThreatScore = c.Bind(surv, "PetThreatScore", 0f,
            "EXPERIMENTAL. Attribute_ThreatScore (id 18) that no creature in the game actually " +
            "carries - dogs read 15, villagers 10, mobs 5 off their data sheets, which is why a " +
            "MULTIPLY modifier could never bind and the dog never pulled aggro. This CREATES the " +
            "attribute via AttributeManager.AddAttribute. OFF BY DEFAULT (0) because the measured " +
            "evidence says this cannot work: attribute 18 is absent from every creature in the game, " +
            "dogs already read ThreatScore 15 against mobs at 5, and a multiplier over a missing " +
            "attribute is a permanent no-op. Set it to ~45 only to run the experiment - the log then " +
            "states outright whether ThreatScore moved, and UNCHANGED is the expected answer that " +
            "closes the aggro axis for good.");

        InheritLog = c.Bind(inh, "LogFirstNApplications", 6,
            "How many inheritance events to log: weapon damage observed, and each armour " +
            "reduction with the host armour it was computed from (0 = none).");
        const string threat = "Threat";
        ThreatTuningEnabled = c.Bind(threat, "EnableThreatTuning", true,
            "The dog carries a real threat score, so mobs it engages do not instantly forget it. " +
            "Implemented as a MULTIPLY modifier on the pet's Attribute_ThreatScore (id 18); 1.0 is " +
            "vanilla, i.e. the dog's aggro is ignored by target selection.");

        DogThreatMultiplier = c.Bind(threat, "DogThreatMultiplier", 1.5f,
            "How threatening the dog looks relative to its vanilla score. 1.5 is retention, not " +
            "generation: mobs that already fight the dog keep fighting it instead of snapping to " +
            "you, but the dog will not yank a mob off you mid-fight. Above ~3 the dog becomes the " +
            "tank and, having no health pool of its own, dies for it.");

        EnableTargetProbe = c.Bind(threat, "EnableTargetProbe", false,
            "READ-ONLY diagnostic, OFF by default. It is verbose - roughly 2,000 log lines in an " +
            "eight-hour session - so it stays quiet unless you are chasing an aggro question. While " +
            "something is fighting near a pet, logs the aggro table every " +
            "6s: each pet's ThreatScore and whether it even HAS Attribute_ThreatScore (id 18), each " +
            "nearby Character's score, and who each engaged mob is actually targeting. Mutates " +
            "nothing - safe to turn on. Answers why nothing ever hits a dog.");

        const string dev = "Dev";
        EnableLoginProbe = c.Bind(dev, "EnableLoginProbe", false,
            "Read-only diagnostic: on login, samples where the companion is relative to the player " +
            "for 120s and prints a verdict on whether vanilla walks it home, warps it, or leaves it. " +
            "Writes nothing to the game. Off by default - the login-recall feature is parked.");

        ProbePetIdentity = c.Bind(dev, "PetIdentityProbe", false,
            "Read-only diagnostic: dumps each pet's serializable components and the DataObject tree " +
            "the game itself writes, which is where the save's pet ids (stnc = 2201) come from. " +
            "This is the probe that would let combat logs be joined to save snapshots. Writes " +
            "nothing; logs at most 6 pets per session.");

        // ---- [Audit] ----------------------------------------------------------------------
        const string pet = "Petting";

        PetMuteComplete = c.Bind(pet, "MuteCompleteSound", true,
            "Stop the sound a dog makes when a petting cycle completes. In vanilla that event is " +
            "wired to one of the \"Dog Cries (High Pitched Cry)\" clips - the ones used for going " +
            "down in a fight - so finishing a pet makes the dog sound like it is dying. This drops " +
            "that one animator event on its way to the AudioSource; death and hurt sounds are " +
            "different events and are untouched. Off = vanilla, still logged.");

        PetMuteEvents = c.Bind(pet, "MuteEventNames", "Petted",
            "Comma-separated animator event names to mute. Only needed if a future game patch " +
            "renames the petting event; the log line below prints the real name for each dog.");

        PetLogSoundEvents = c.Bind(pet, "LogSoundEvents", false,
            "Print one line per animator sound event a dog fires, with the clip names it would " +
            "play. One line per event per session, not per bark. Set false once the petting event " +
            "is confirmed - this is how we found the name in the first place.");

        PetLogOneShots = c.Bind(pet, "LogDogOneShots", false,
            "Second, independent probe: print every AudioSource one-shot that starts on a dog, " +
            "whatever route it took. This exists because the petting cry may come straight from a " +
            "legacy animation event rather than the AnimatorEventPlaySounds table, and then the " +
            "event log above stays silent. Deduped per clip and source. Set false when done.");

        const string audit = "Audit";
        AuditEnabled = c.Bind(audit, "Enabled", false,
            "Read-only kennel/dog reconnaissance, OFF by default. Turn it on when you want the dump: " +
            "it runs once automatically as soon as a kennel and a dog both exist (or set IntervalSeconds " +
            "to repeat it): kennel dog-box and food containers, release-when-grown flag, worker " +
            "capacity and assigned villagers, every component on each dog, each dog's unique id, " +
            "age, perks manager, serializable list and full named attribute table, plus a compact " +
            "player attribute table for scale comparison. Writes nothing to game state.");

        AuditIntervalSeconds = c.Bind(audit, "IntervalSeconds", 0f,
            "Repeat the full audit dump on a timer, in seconds. 0 = off, and the single automatic " +
            "pass is all you get. There is no keybind: this mod changes nothing the player sees or " +
            "presses. Use this when you want repeated dumps after feeding the trough, adding a " +
            "second dog, or while a pup matures. Minimum 10 seconds; values below that are ignored.");

        AuditChangeAlerts = c.Bind(audit, "ChangeAlerts", true,
            "Print one line when a dog's numbers actually move (fed, aged, strength, vitality, dog " +
            "combat, dogs added or lost). This replaces the old behaviour of dumping the entire sixty-" +
            "line audit every time a dog aged a fraction, which is what flooded the console. The full " +
            "dump still runs once automatically, and IntervalSeconds repeats it. Off = completely " +
            "silent between change lines.");

        // ---- [Breeding] -------------------------------------------------------------------
        const string breed = "Breeding";

        BreedEnabled = c.Bind(breed, "Enabled", false,
            "Valheim-style procreation: no sexes, two grown dogs OF THIS KENNEL within range produce "
            + "a pup. Off = the loop never runs (patches stay installed, they only log boxes).");

        BreedInterval = c.Bind(breed, "IntervalSeconds", 15f,
            "How often the loop looks for a breeding opportunity. Minimum 2 seconds. This is not how "
            + "fast pups appear - cooldown and food decide that.");

        BreedRadius = c.Bind(breed, "Radius", 20f,
            "How close two grown dogs of the same kennel must be TO EACH OTHER to breed, in metres. "
            + "0 = 20m. Measured live, dogs roam 16-21m apart almost constantly, so the old 12m rule "
            + "only fired by coincidence. This is dog-to-dog distance, not distance from the kennel: grown dogs cannot "
            + "be put back in the pen, so they only ever roam its premise and a kennel-anchored test "
            + "could never pass twice. The area dogs must stand in is the kennel's premise collider.");


        BreedRoam = c.Bind(breed, "MaxRoam", 25f,
            "How far from the pen a grown dog may stand and still count for this kennel, in metres. "
            + "This is a FLOOR on the kennel's premise collider, not a replacement for it: the collider "
            + "measures the pen, and released dogs roam well outside it, which made the gate see 0-1 "
            + "dogs at a time. 0 = trust the collider alone.");

        BreedCap = c.Bind(breed, "MaxDogs", 16,
            "Per-kennel safety net: hard cap on dogs (pups included) hosted by this one kennel, so no single "
            + "pen breeds itself into a lag machine. This is the Valheim behaviour and pups/boxes count "
            + "the same way. The settlement-wide allowance (MilitiaDogRatio) governs the total pack, so "
            + "keep this at or above that number or the pen stops first. 0 = no cap.");

        BreedMilitiaRatio = c.Bind(breed, "MilitiaDogRatio", 1f,
            "Dogs allowed per militia slot that the settlement's Eye of Odin grants, counted across the "
            + "WHOLE save rather than per kennel. 1 = as many dogs as your militia, so a tier 3 Eye (10 slots) "
            + "allows 10 dogs and upgrading the Eye is what raises the dog allowance. At the allowance no "
            + "kennel starts a new pup; no dog already alive is removed. 0 = off, leaving per-kennel MaxDogs "
            + "as the only cap.");

        BreedMilitiaMin = c.Bind(breed, "MilitiaDogMin", 2,
            "Floor for the militia-scaled allowance, so a settlement with no Eye of Odin yet still keeps a "
            + "breeding pair. Only used while MilitiaDogRatio is above 0.");

        BreedMilitiaMax = c.Bind(breed, "MilitiaDogMax", 16,
            "Hard ceiling on the militia-scaled allowance, whatever the Eye of Odin grants, so a huge village "
            + "cannot breed itself into a lag machine. 0 = no ceiling.");

        BreedCooldown = c.Bind(breed, "CooldownMinutes", 20f,
            "Minutes before the same kennel breeds again. A lone pair breeds serially; a third grown "
            + "dog is what turns it into a pipeline, exactly as asksvin pens behave.");

        BreedRequireFood = c.Bind(breed, "RequireFood", true,
            "Only breed when the kennel feeder holds food. Breeding is meant to be a project, not a "
            + "tap - the feeder is the project.");

        BreedMinFood = c.Bind(breed, "MinFoodItems", 1,
            "How many items the kennel feeder must hold for breeding to be allowed.");

        BreedInheritCoat = c.Bind(breed, "InheritCoat", true,
            "Blend the two parents' coat colour into the pup. Colour is a single 0-1 float that the "
            + "kennel copies from the dog-box item onto the dog, so the pup's coat is decided before "
            + "the box is handed over. This is an addition, not a vanilla rule: the base game has no "
            + "dog breeding at all, so nothing inherited before this mod did it.");

        BreedCoatJitter = c.Bind(breed, "CoatJitter", 0.06f,
            "How far a pup may drift from the parents' midpoint, on the same 0-1 scale. 0 makes every "
            + "sibling identical to the average of its parents; 0.15 gives a visibly muddy litter.");

        BreedCoatMutation = c.Bind(breed, "CoatMutationChance", 0.05f,
            "Chance per pup of ignoring both parents and rolling a completely fresh coat, so a pen "
            + "never converges on one colour. 0 = strict inheritance.");

        BreedRandomColor = c.Bind(breed, "RandomCoat", false,
            "Roll a random coat colour on the pup instead of the item default. Live dogs expose no "
            + "colour to inherit from - colour lives on the box - so this is a roll, not inheritance. "
            + "Off keeps the species default.");
    }
}
