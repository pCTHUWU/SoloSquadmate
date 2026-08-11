using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using HarmonyLib;

namespace soloSquadmate
{
    [BepInPlugin("local.solosquadmate", "SoloSquadmate", "0.2.0")]
    // Soft: SAIN is optional, but when it is installed BepInEx must load it *before* us. Without
    // this we load first (plugin 637 vs SAIN's 652 in a real log), SainIntegration finds nothing in
    // Chainloader.PluginInfos, and the follow layer registers at its standalone priority — silently
    // outranking SAIN's combat AI, which is the exact thing it is supposed to yield to.
    [BepInDependency("me.sol.sain", BepInDependency.DependencyFlags.SoftDependency)]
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
        public static ConfigEntry<float> StartFollowDistance = null!;
        public static ConfigEntry<bool> ShowOnDynamicMaps = null!;
        public static ConfigEntry<bool> HighlightCompanion = null!;
        public static ConfigEntry<float> RecallDistance = null!;
        public static ConfigEntry<bool> CompanionLooting = null!;
        public static ConfigEntry<bool> AlliesLootable = null!;

        public static Harmony HarmonyInstance = null!;

        private void Awake()
        {
            Log = Logger;

            Enabled = Config.Bind(
                "General",
                "Enabled",
                true,
                "Spawn AI companions near you at the start of PMC raids.");

            CompanionCount = Config.Bind(
                "General",
                "Companion Count",
                1,
                new ConfigDescription(
                    "How many AI companions to spawn.",
                    new AcceptableValueRange<int>(1, 4)));

            Difficulty = Config.Bind(
                "General",
                "Companion Difficulty",
                BotDifficulty.hard,
                "Combat difficulty of the spawned companions.");

            const string roleHelp =
                "What this companion spawns as, which decides its loadout and how it fights. "
                    + "'Match Player' is a PMC of your own faction. Guards (Reshala, Gluhar, "
                    + "Sanitar, Kolontay, Shturman) bring their unit's kit. Raider and Rogue are "
                    + "the toughest; Scav is the weakest; Sniper hangs back at range rather than "
                    + "sticking close. 'Random' rolls this slot fresh at the start of every raid, "
                    + "independently of the other slots. Only applies to companions you actually "
                    + "spawn - a role set here past your Companion Count does nothing.";

            Companion1Role = Config.Bind("Roles", "Companion 1 Role", CompanionRole.MatchPlayer, roleHelp);
            Companion2Role = Config.Bind("Roles", "Companion 2 Role", CompanionRole.MatchPlayer, roleHelp);
            Companion3Role = Config.Bind("Roles", "Companion 3 Role", CompanionRole.MatchPlayer, roleHelp);
            Companion4Role = Config.Bind("Roles", "Companion 4 Role", CompanionRole.MatchPlayer, roleHelp);

            StartFollowDistance = Config.Bind(
                "Follow",
                "Start Follow Distance",
                30f,
                "Leash length: how far (meters) a companion may wander before it comes back to you. "
                    + "Below this it is free to patrol, take cover and fight on its own. Raise for more "
                    + "independence, lower to keep it glued to you.");

            ShowOnDynamicMaps = Config.Bind(
                "Integration",
                "Show On Dynamic Maps",
                true,
                "Show each companion's live position as a marker on the Dynamic Maps overlay, if installed.");

            HighlightCompanion = Config.Bind(
                "Visuals",
                "Highlight Companions",
                true,
                "Draw a through-walls outline around your companions using EFT's own highlight shader.");

            RecallDistance = Config.Bind(
                "Follow",
                "Recall Distance",
                50f,
                "Hard leash: past this distance a companion breaks off whatever fight it's in and "
                    + "returns to you. Stops them chasing a target across the map. Always treated as at "
                    + "least the Start Follow Distance.");

            CompanionLooting = Config.Bind(
                "Combat",
                "Companion Looting",
                true,
                "Let companions loot corpses and pick up items. This enables EFT's own dead-body "
                    + "looting behaviour, which is switched off for normal PMCs, rather than a custom "
                    + "loot system. Item dropping stays off so they don't shed gear at random.");

            AlliesLootable = Config.Bind(
                "Combat",
                "Allies Lootable",
                true,
                "Whether a dead companion's body can be looted, by you or by other bots. On keeps "
                    + "vanilla behaviour: you can recover their kit, and Looting Bots' AI can strip "
                    + "them before you get there. Off seals the corpse to everyone, so a squadmate's "
                    + "gear is simply lost with them.");

            HarmonyInstance = new Harmony("local.solosquadmate");
            var harmony = HarmonyInstance;
            harmony.PatchAll(typeof(Plugin).Assembly);

            BigBrain.CompanionFollowLayer.Register();

            Log.LogInfo($"SoloSquadmate 0.2.0 loaded. (build {BuildStamp.Value})");
        }

        private void Update()
        {
            CompanionHighlight.Instance.Render(CompanionSpawner.Companions);
            CompanionThreatSharing.Tick();
            SpottedEnemyIndicators.Tick();
            CompanionWatchdog.Tick();
            CompanionCallouts.Tick();
            CompanionSuppression.Tick();
            CompanionScavenging.Tick();
            SainIntegration.Tick();
        }
    }
}
