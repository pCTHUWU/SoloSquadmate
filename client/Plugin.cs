using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using HarmonyLib;

namespace soloSquadmate
{
    [BepInPlugin("local.solosquadmate.dev", "SoloSquadmate (dev)", "0.2.0")]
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
        public static ConfigEntry<float> StopFollowDistance = null!;
        public static ConfigEntry<bool> ShowOnDynamicMaps = null!;
        public static ConfigEntry<bool> HighlightCompanion = null!;
        public static ConfigEntry<bool> ShareGroupId = null!;
        public static ConfigEntry<bool> HideCompanionIndicators = null!;
        public static ConfigEntry<bool> ExcludeCompanionsFromRoaming = null!;
        public static ConfigEntry<float> RecallDistance = null!;
        public static ConfigEntry<bool> ShareThreats = null!;
        public static ConfigEntry<bool> FriendlyFireSafety = null!;
        public static ConfigEntry<bool> ShowSpottedEnemies = null!;
        public static ConfigEntry<float> SpottedEnemyMaxDistance = null!;
        public static ConfigEntry<bool> StuckRecovery = null!;
        public static ConfigEntry<bool> NotifyCompanionDeath = null!;
        public static ConfigEntry<bool> EnableCallouts = null!;
        public static ConfigEntry<bool> UseFormation = null!;
        public static ConfigEntry<float> FormationSpacing = null!;
        public static ConfigEntry<bool> CombatRegroup = null!;
        public static ConfigEntry<float> CombatRegroupDistance = null!;
        public static ConfigEntry<bool> CompanionLooting = null!;
        public static ConfigEntry<bool> CompanionLootAnything = null!;
        public static ConfigEntry<bool> CompanionSelfCare = null!;
        public static ConfigEntry<bool> CapEngagementRange = null!;
        public static ConfigEntry<float> EngagementRange = null!;
        public static ConfigEntry<bool> WoundedSelfPreservation = null!;
        public static ConfigEntry<bool> SuppressionFire = null!;
        public static ConfigEntry<float> SuppressionMaxDistance = null!;
        public static ConfigEntry<float> SuppressionMinMagazine = null!;
        public static ConfigEntry<float> SuppressionCooldown = null!;
        public static ConfigEntry<float> SuppressionSightingMemory = null!;
        public static ConfigEntry<bool> ScavengingEnabled = null!;
        public static ConfigEntry<bool> ScavengeForMeds = null!;
        public static ConfigEntry<bool> ScavengeForAmmo = null!;
        public static ConfigEntry<float> ScavengeMaxDistance = null!;
        public static ConfigEntry<int> ScavengeMaxItems = null!;
        public static ConfigEntry<float> ScavengeCooldown = null!;
        public static ConfigEntry<bool> DebugSuppression = null!;
        public static ConfigEntry<bool> DebugScavenging = null!;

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

            StopFollowDistance = Config.Bind(
                "Follow",
                "Stop Follow Distance",
                15f,
                "How close (meters) a companion gets before it stops closing in and goes back to acting "
                    + "on its own. Kept well below the leash length on purpose - too small a gap between "
                    + "the two makes it repeatedly start and stop, which looks like stuttering.");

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

            ShareGroupId = Config.Bind(
                "Integration",
                "Share Group Id With Companions",
                true,
                "Give companions your group id so other mods (e.g. Accessibility Indicators) treat them "
                    + "as teammates rather than strangers, which is what their teammate footstep/indicator "
                    + "filters key off of.");

            HideCompanionIndicators = Config.Bind(
                "Integration",
                "Hide Companion Indicators",
                true,
                "Suppress Accessibility Indicators' footstep/gear indicators for your companions. "
                    + "That mod's own 'Show Teammates' toggle only applies to non-AI squadmates, so AI "
                    + "companions keep showing without this. Shot and voice indicators are left visible.");

            ExcludeCompanionsFromRoaming = Config.Bind(
                "Integration",
                "Exclude Companions From Roaming",
                true,
                "Stop Salco's Roaming Bots from sending your companions off to wander once they've "
                    + "caught up to you. Only your companions are excluded; every other PMC still roams.");

            RecallDistance = Config.Bind(
                "Follow",
                "Recall Distance",
                50f,
                "Hard leash: past this distance a companion breaks off whatever fight it's in and "
                    + "returns to you. Stops them chasing a target across the map. Always treated as at "
                    + "least the Start Follow Distance.");

            ShareThreats = Config.Bind(
                "Combat",
                "Share Threats",
                true,
                "Tell companions who is shooting at you, and share contacts between them. Vanilla bots "
                    + "only react to enemies they personally spotted, so without this a companion can "
                    + "stand next to you while you're taking fire from a direction it hasn't noticed.");

            FriendlyFireSafety = Config.Bind(
                "Combat",
                "Friendly Fire Safety",
                true,
                "Stop companions taking a shot while you (or another companion) are in their firing "
                    + "lane. Costs them a little responsiveness in cluttered fights, but stops them "
                    + "shooting you in the back while following.");

            ShowSpottedEnemies = Config.Bind(
                "Combat",
                "Show Enemies Spotted By Companions",
                true,
                "Draw an on-screen indicator pointing at enemies your companions can see, using the "
                    + "same indicator UI as Accessibility Indicators (required). Turns your companions "
                    + "into spotters rather than just extra guns.");

            SpottedEnemyMaxDistance = Config.Bind(
                "Combat",
                "Spotted Enemy Max Distance",
                120f,
                "Only show spotted-enemy indicators for enemies within this distance of you.");

            StuckRecovery = Config.Bind(
                "General",
                "Stuck Recovery",
                true,
                "Watch for companions that stop making progress while trying to reach you (snagged on "
                    + "geometry or a doorway) and recover them. Tries re-pathing first and only "
                    + "teleports as a last resort.");

            NotifyCompanionDeath = Config.Bind(
                "General",
                "Notify On Companion Death",
                true,
                "Show an on-screen notification when one of your companions dies, so you know you're "
                    + "a teammate down rather than wondering where they went.");

            EnableCallouts = Config.Bind(
                "Combat",
                "Enable Callouts",
                true,
                "Let companions speak using EFT's own phrase system - calling contacts, and reacting "
                    + "when they're hit. Uses each bot's real voice, so it sounds like the game rather "
                    + "than added audio.");

            UseFormation = Config.Bind(
                "Follow",
                "Use Formation",
                true,
                "Give each companion its own slot in a loose arc behind you instead of all of them "
                    + "pathing to your exact position, which otherwise piles them up in doorways and "
                    + "across your line of fire.");

            FormationSpacing = Config.Bind(
                "Follow",
                "Formation Spacing",
                10f,
                "How far (meters) companions hold from you when in formation. Clamped between 2 and "
                    + "the Stop Follow Distance so their slot never ends up on the far side of you.");

            CombatRegroup = Config.Bind(
                "Combat",
                "Combat Regroup",
                true,
                "Tighten the leash while you're in a fight so companions close in and support you, "
                    + "instead of sitting at the edge of their wander radius doing nothing while you "
                    + "take fire.");

            CombatRegroupDistance = Config.Bind(
                "Combat",
                "Combat Regroup Distance",
                15f,
                "The leash length used while you're in a fight. Only applies to companions not "
                    + "already engaged with an enemy of their own.");

            CompanionLooting = Config.Bind(
                "Combat",
                "Companion Looting",
                true,
                "Let companions loot corpses and pick up items. This enables EFT's own dead-body "
                    + "looting behaviour, which is switched off for normal PMCs, rather than a custom "
                    + "loot system. Item dropping stays off so they don't shed gear at random.");

            CompanionLootAnything = Config.Bind(
                "Combat",
                "Companion Loots Anything",
                false,
                "Let companions take any item rather than only what the game considers worth taking. "
                    + "Off by default: with it on they fill their rig with junk and then have no room "
                    + "left for a genuinely good find.");

            CompanionSelfCare = Config.Bind(
                "Combat",
                "Companion Self Care",
                true,
                "Let companions heal from their rig and pockets, not just their secure container, and "
                    + "use food/drink. Normal bots will sit on a bleed with a bandage they refuse to "
                    + "reach for.");

            CapEngagementRange = Config.Bind(
                "Combat",
                "Cap Engagement Range",
                true,
                "Stop companions picking fights with enemies at extreme range. The recall leash only "
                    + "drags them back after they've already chased something across the map; this "
                    + "prevents them starting that chase at all.");

            EngagementRange = Config.Bind(
                "Combat",
                "Engagement Range",
                100f,
                "Furthest distance (meters) at which a companion will take an interest in an enemy. "
                    + "Minimum 20. Lower keeps them focused on threats near you.");

            WoundedSelfPreservation = Config.Bind(
                "Combat",
                "Wounded Self Preservation",
                true,
                "Make companions break for cover once they're damaged instead of standing in the open "
                    + "trading shots until they go down.");

            SuppressionFire = Config.Bind(
                "Combat",
                "Suppression Fire",
                true,
                "Let companions put bursts onto an enemy's last known position when they know where "
                    + "it is but can't see it - behind cover, in foliage, holding an angle. Vanilla "
                    + "bots just wait that out, which is why one can stand next to you doing nothing "
                    + "while you're pinned. Only fires while you're actually in a fight, and never "
                    + "at a target it can already see, so it doesn't take over ordinary combat. "
                    + "A companion will never suppress on its last magazine, so this can only "
                    + "spend ammo it can reload.");

            SuppressionMaxDistance = Config.Bind(
                "Combat",
                "Suppression Max Distance",
                80f,
                "Furthest distance (meters) at which a companion will suppress a remembered "
                    + "position. Beyond this the sighting is usually too stale to be worth the ammo.");

            SuppressionMinMagazine = Config.Bind(
                "Combat",
                "Suppression Min Magazine",
                0.5f,
                new ConfigDescription(
                    "How full the current magazine must be before a companion will suppress, as a "
                        + "fraction of its capacity. A fraction rather than a round count because "
                        + "15 rounds is half a 30-round magazine but a quarter of a 60. Raise it to "
                        + "make them hoard, lower it to make them freer with ammo.",
                    new AcceptableValueRange<float>(0.1f, 1f)));

            SuppressionCooldown = Config.Bind(
                "Combat",
                "Suppression Cooldown",
                12f,
                "Minimum seconds between one companion's suppression bursts. Without a gap they "
                    + "empty their kit into cover over a single engagement.");

            ScavengingEnabled = Config.Bind(
                "Scavenging",
                "Need Driven Scavenging",
                true,
                "Let companions take what they actually need off nearby bodies. Vanilla bot looting "
                    + "sweeps for valuable gear and has no idea a companion is bleeding with nothing "
                    + "to stop it with. Only runs out of combat, and only for bodies close to you.");

            ScavengeForMeds = Config.Bind(
                "Scavenging",
                "Scavenge For Meds",
                true,
                "Go looking for a bandage or medkit when bleeding with nothing usable carried. "
                    + "Uses the game's own judgement of whether an item would treat the bleed.");

            ScavengeForAmmo = Config.Bind(
                "Scavenging",
                "Scavenge For Ammo",
                true,
                "Go looking for a loaded magazine when down to the one in the gun. Compatibility is "
                    + "checked against the companion's actual weapon, not just calibre.");

            ScavengeMaxDistance = Config.Bind(
                "Scavenging",
                "Scavenge Max Distance",
                25f,
                "How far (meters) a companion will walk to a body. Kept short on purpose: it is "
                    + "also bounded by how far the body is from you, so they can't wander off.");

            ScavengeMaxItems = Config.Bind(
                "Scavenging",
                "Scavenge Max Items",
                2,
                new ConfigDescription(
                    "Most items taken from a single body in one visit. Low by default so they grab "
                        + "what they need and rejoin you rather than stripping the corpse.",
                    new AcceptableValueRange<int>(1, 6)));

            ScavengeCooldown = Config.Bind(
                "Scavenging",
                "Scavenge Cooldown",
                20f,
                "Minimum seconds before a companion will make another scavenging trip.");

            SuppressionSightingMemory = Config.Bind(
                "Combat",
                "Suppression Sighting Memory",
                20f,
                new ConfigDescription(
                    "How old (seconds) a sighting may be and still be worth putting rounds into. "
                        + "This was the single biggest blocker in testing: at 8 seconds it "
                        + "rejected 427 otherwise-valid opportunities in one raid, with a median "
                        + "age of 21s. Higher means more suppression but more shooting at where "
                        + "someone used to be.",
                    new AcceptableValueRange<float>(4f, 60f)));

            DebugSuppression = Config.Bind(
                "Debug",
                "Log Why Suppression Declined",
                true,
                "Log the first gate that stopped a companion suppressing, each time the reason "
                    + "changes. Suppression has a long chain of conditions, so without this a "
                    + "companion that never fires looks identical to one that is broken. On by "
                    + "default in the dev build because suppression is still unproven - turn it "
                    + "off once it's confirmed working.");

            DebugScavenging = Config.Bind(
                "Debug",
                "Log Why Scavenging Declined",
                true,
                "Log the first reason a companion didn't go scavenging, each time the reason "
                    + "changes. Scavenging correctly does nothing most of the time, so silence "
                    + "alone can't tell you it works. The 'no reachable body' line also reports "
                    + "how many corpses the game world knows about, which is what distinguishes "
                    + "'nothing nearby' from 'we're reading the wrong list'. On by default while "
                    + "scavenging is unproven.");

            HarmonyInstance = new Harmony("local.solosquadmate.dev");
            var harmony = HarmonyInstance;
            harmony.PatchAll(typeof(Plugin).Assembly);

            BigBrain.CompanionFollowLayer.Register();

            Log.LogInfo("SoloSquadmate (dev) 0.2.0 loaded.");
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
        }
    }
}
