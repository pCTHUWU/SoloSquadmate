using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using HarmonyLib;

namespace soloSquadmate
{
    [BepInPlugin("local.solosquadmate", "SoloSquadmate", "0.3.0")]
    // Soft rather than hard: the mod still spawns allies without SAIN, they just fall back to
    // vanilla brain behaviour. It stays declared so BepInEx loads SAIN first, which is what lets
    // SainAllyCheck see whether SAIN actually took each ally.
    [BepInDependency("me.sol.sain", BepInDependency.DependencyFlags.SoftDependency)]
    // Hard: the follow layer is registered through BigBrain's BrainManager, and SAIN requires
    // BigBrain anyway, so there is no configuration where this mod is useful without it.
    [BepInDependency("xyz.drakia.bigbrain")]
    public class Plugin : BaseUnityPlugin
    {
        public static ManualLogSource? Log;

        public static ConfigEntry<bool> Enabled = null!;
        public static ConfigEntry<int> CompanionCount = null!;
        public static ConfigEntry<BotDifficulty> Difficulty = null!;
        public static ConfigEntry<CompanionRole> Companion1Role = null!;
        public static ConfigEntry<CompanionRole> Companion2Role = null!;
        public static ConfigEntry<CompanionRole> Companion3Role = null!;
        public static ConfigEntry<CompanionRole> Companion4Role = null!;
        public static ConfigEntry<bool> RandomIncludesBosses = null!;
        public static ConfigEntry<bool> KeepAlliesNear = null!;
        public static ConfigEntry<float> MaxDistanceFromYou = null!;
        public static ConfigEntry<bool> ShowOnDynamicMaps = null!;
        public static ConfigEntry<bool> HighlightCompanion = null!;

        public static Harmony HarmonyInstance = null!;

        private void Awake()
        {
            Log = Logger;

            Enabled = Config.Bind(
                "General",
                "Enabled",
                true,
                "Spawn AI allies near you at the start of PMC raids.");

            CompanionCount = Config.Bind(
                "General",
                "Ally Count",
                1,
                new ConfigDescription(
                    "How many AI allies to spawn.",
                    new AcceptableValueRange<int>(1, 4)));

            Difficulty = Config.Bind(
                "General",
                "Ally Difficulty",
                BotDifficulty.hard,
                "Bot difficulty the allies spawn at. This is a spawn attribute rather than a "
                    + "behaviour setting - SAIN reads it, along with its own per-difficulty settings.");

            const string roleHelp =
                "What this ally spawns as, which decides its loadout and which brain it gets - and "
                    + "therefore how SAIN drives it. 'Match Player' is a PMC of your own faction. "
                    + "Guards (Reshala, Gluhar, Sanitar, Kolontay, Shturman) bring their unit's kit. "
                    + "Raider and Rogue are the toughest; Sniper hangs back at range. Bosses "
                    + "(Killa, Tagilla, Reshala, Gluhar, Sanitar, Shturman, Kaban, Kolontay, "
                    + "Partisan, Cultist Priest and the three Goons) bring boss kit and boss AI. "
                    + "'Random' rolls this slot fresh at the start of every raid, independently of "
                    + "the other slots, from whatever 'Random Includes Bosses' allows. "
                    + "A role set past your Ally Count does nothing.";

            Companion1Role = Config.Bind("Roles", "Ally 1 Role", CompanionRole.Random, roleHelp);
            Companion2Role = Config.Bind("Roles", "Ally 2 Role", CompanionRole.Random, roleHelp);
            Companion3Role = Config.Bind("Roles", "Ally 3 Role", CompanionRole.Random, roleHelp);
            Companion4Role = Config.Bind("Roles", "Ally 4 Role", CompanionRole.Random, roleHelp);

            RandomIncludesBosses = Config.Bind(
                "Roles",
                "Random Includes Bosses",
                true,
                "Whether a 'Random' slot may roll a boss. On, it picks from all 25 roles, 13 of "
                    + "which are bosses - so a Random ally is a boss slightly more often than not. "
                    + "Off, it picks from the original 12 PMC, raider, rogue, sniper and guard "
                    + "roles only. Either way the pool is unweighted, and either way a boss you "
                    + "set explicitly on a slot still spawns - this only governs Random.");

            KeepAlliesNear = Config.Bind(
                "Follow",
                "Keep Allies Near You",
                true,
                "Stop allies wandering off, without taking any decision away from SAIN. SAIN still "
                    + "chooses targets, when to shoot, when to take cover and how to path - this "
                    + "only shortens a destination that would have taken the ally further from you "
                    + "than the distance below. Off means SAIN is completely unconstrained and "
                    + "allies fight their own war wherever it leads.");

            MaxDistanceFromYou = Config.Bind(
                "Follow",
                "Max Distance From You",
                50f,
                new ConfigDescription(
                    "How far (meters) an ally may be sent from you. Inside this, SAIN's destination "
                        + "is used untouched, so it can flank, break contact and reposition freely. "
                        + "Outside it, the destination is pulled back along the same bearing rather "
                        + "than snapping the ally to your feet. Low values fight SAIN's tactics and "
                        + "produce a bot that hugs you; high values let it drift far enough to be "
                        + "fighting a different battle.",
                    new AcceptableValueRange<float>(15f, 200f)));

            // Restored in 0.3.0 after being cut with the rest of the visuals. They matter more now
            // than they did: allies no longer follow you, so knowing where one is stopped being a
            // convenience and became the only way to find it.
            ShowOnDynamicMaps = Config.Bind(
                "Visuals",
                "Show On Dynamic Maps",
                true,
                "Show each ally's live position as a marker on the Dynamic Maps overlay, if installed.");

            HighlightCompanion = Config.Bind(
                "Visuals",
                "Highlight Allies",
                true,
                "Draw a through-walls outline around your allies using EFT's own highlight shader.");

            HarmonyInstance = new Harmony("local.solosquadmate");
            HarmonyInstance.PatchAll(typeof(Plugin).Assembly);

            // In Awake rather than at raid start: BigBrain builds a bot's layer set when the brain
            // is created, so a layer registered later would miss bots that already exist. The soft
            // dependency on SAIN above is what makes this safe - SAIN's Awake has run by now, so
            // its loaded preset is readable and the layer can sit just below its combat layers.
            BigBrain.AllyFollowLayer.Register();

            Log.LogInfo($"SoloSquadmate 0.3.0 loaded. (build {BuildStamp.Value})");
        }

        // Everything that used to run here - the follow layer's bookkeeping, suppression,
        // scavenging, callouts, the stuck watchdog and the spotted-enemy overlay - is gone. SAIN
        // drives the allies. What remains is threat sharing, the outline, and reaping allies that
        // have died so the tracked list does not accumulate corpses.
        private void Update()
        {
            CompanionSpawner.ReapDead();
            CompanionHighlight.Instance.Render(CompanionSpawner.Companions);
            CompanionThreatSharing.Tick();
            SainAllyCheck.Tick();
        }
    }
}
