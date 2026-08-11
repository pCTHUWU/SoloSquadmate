using System.Collections.Generic;
using System.Linq;

namespace soloSquadmate
{
    /// <summary>
    /// What a companion spawns as. The role decides its loadout, its combat settings and - the part
    /// that actually constrains this feature - which brain it gets.
    /// </summary>
    // Public because Plugin exposes ConfigEntry<CompanionRole> fields publicly.
    public enum CompanionRole
    {
        /// <summary>A PMC of your own faction. The original behaviour.</summary>
        MatchPlayer = 0,

        /// <summary>Rolled independently for this slot each time a raid starts.</summary>
        Random,

        PmcBear,
        PmcUsec,

        // Scav and CrazedScav (assault / cursedAssault) were removed after testing: the plain scav
        // brains did not behave as squadmates. The guard roles below are also Savage-side but run
        // their own unit strategies rather than the generic scav one.

        /// <summary>Raider. Good kit and hard to kill.</summary>
        Raider,

        /// <summary>Rogue (ex-USEC). Heavy kit, strong at range.</summary>
        Rogue,

        /// <summary>Scav marksman. Long-range support rather than a follower.</summary>
        Sniper,

        ReshalaGuard,
        GluharAssault,
        GluharSecurity,
        GluharScout,
        SanitarGuard,
        KolontayGuard,
        ShturmanGuard,
    }

    /// <summary>
    /// Maps a role onto the WildSpawnType name the server generates from, plus the brain that role
    /// ends up with.
    ///
    /// The brain used to matter because a custom BigBrain follow layer had to be registered against
    /// it, and a role whose brain was not registered spawned an ally that ignored you. That layer is
    /// gone as of 0.3.0 - SAIN drives the ally - so the brain now matters for a different reason:
    /// it decides which of SAIN's behaviour sets applies, and whether SAIN takes the bot at all.
    /// SAIN destroys its own component for a bot whose brain its preset does not cover, which is
    /// what <see cref="SainAllyCheck"/> exists to report.
    ///
    /// The names come from each strategy class's ShortName() in Assembly-CSharp - they are not
    /// derivable from the role name (followerBully reports "FollowerBully" but
    /// followerKolontaySecurity reports "KolonSec").
    ///
    /// True bosses are still absent, but the original reason no longer applies: they were excluded
    /// because their dedicated combat layers (BossKillaLayer, BossTagillaMainLayer, the Gluhar
    /// hierarchy) outranked the follow layer. With no follow layer to outrank, nothing structural
    /// stops them - they are simply untested as allies.
    /// </summary>
    internal static class CompanionRoles
    {
        private sealed class RoleInfo
        {
            public RoleInfo(string spawnType, string brain, bool isPmc)
            {
                SpawnType = spawnType;
                Brain = brain;
                IsPmc = isPmc;
            }

            /// <summary>WildSpawnType name, sent to the server mod verbatim.</summary>
            public string SpawnType { get; }

            /// <summary>
            /// BaseBrain.ShortName() for this role's strategy. Kept as documentation of what each
            /// role actually yields: it is the name to compare against SAIN's log when SAIN
            /// declines a bot, and the reason two roles can behave alike despite different kit.
            /// </summary>
            public string Brain { get; }

            public bool IsPmc { get; }
        }

        private static readonly Dictionary<CompanionRole, RoleInfo> _roles = new Dictionary<CompanionRole, RoleInfo>
        {
            [CompanionRole.PmcBear]        = new RoleInfo("pmcBEAR", "PmcBear", true),
            [CompanionRole.PmcUsec]        = new RoleInfo("pmcUSEC", "PmcUsec", true),
            [CompanionRole.Raider]         = new RoleInfo("pmcBot", "PMC", false),
            [CompanionRole.Rogue]          = new RoleInfo("exUsec", "ExUsec", false),
            [CompanionRole.Sniper]         = new RoleInfo("marksman", "Marksman", false),
            [CompanionRole.ReshalaGuard]   = new RoleInfo("followerBully", "FollowerBully", false),
            [CompanionRole.GluharAssault]  = new RoleInfo("followerGluharAssault", "FollowerGluharAssault", false),
            [CompanionRole.GluharSecurity] = new RoleInfo("followerGluharSecurity", "FollowerGluharProtect", false),
            [CompanionRole.GluharScout]    = new RoleInfo("followerGluharScout", "FollowerGluharScout", false),
            [CompanionRole.SanitarGuard]   = new RoleInfo("followerSanitar", "FollowerSanitar", false),
            [CompanionRole.KolontayGuard]  = new RoleInfo("followerKolontaySecurity", "KolonSec", false),
            [CompanionRole.ShturmanGuard]  = new RoleInfo("followerKojaniy", "FollowerKojaniy", false),
        };

        private static readonly System.Random _rng = new System.Random();

        /// <summary>
        /// Resolves a configured role to a concrete one. Called once per companion at spawn, so a
        /// Random slot is rolled fresh each raid and independently of the other slots.
        /// </summary>
        public static CompanionRole Resolve(CompanionRole role)
        {
            if (role != CompanionRole.Random)
            {
                return role;
            }

            // MatchPlayer is absent from the table, so the roll only ever lands on a concrete role.
            List<CompanionRole> pool = _roles.Keys.ToList();
            return pool[_rng.Next(pool.Count)];
        }

        /// <summary>
        /// WildSpawnType name for a role. MatchPlayer resolves against the player's own faction,
        /// which is why it needs the side passed in rather than being a table entry.
        /// </summary>
        public static string SpawnTypeFor(CompanionRole role, bool playerIsBear)
        {
            role = Resolve(role);

            if (role == CompanionRole.MatchPlayer)
            {
                return playerIsBear ? "pmcBEAR" : "pmcUSEC";
            }

            return _roles.TryGetValue(role, out RoleInfo info) ? info.SpawnType : "pmcUSEC";
        }

        /// <summary>Role configured for the given companion index (0-based).</summary>
        public static CompanionRole ForIndex(int index)
        {
            switch (index)
            {
                case 0: return Plugin.Companion1Role.Value;
                case 1: return Plugin.Companion2Role.Value;
                case 2: return Plugin.Companion3Role.Value;
                case 3: return Plugin.Companion4Role.Value;
                default: return CompanionRole.MatchPlayer;
            }
        }
    }
}
