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

        /// <summary>Ordinary scav. Poor kit, but numbers.</summary>
        Scav,

        /// <summary>Cultist-adjacent crazed scav: aggressive, erratic.</summary>
        CrazedScav,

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
    /// Maps a role onto the two things the rest of the mod needs: the WildSpawnType name the server
    /// generates from, and the brain name the follow layer must be registered against.
    ///
    /// The brain name is the constraint that shapes this whole feature. BigBrain attaches a custom
    /// layer by brain name, so a role whose brain isn't registered spawns a companion that is
    /// friendly and then completely ignores you. The names come from each strategy class's
    /// ShortName() in Assembly-CSharp - they are not derivable from the role name (followerBully
    /// reports "FollowerBully" but followerKolontaySecurity reports "KolonSec").
    ///
    /// True bosses are deliberately absent. Their strategies carry dedicated combat layers
    /// (BossKillaLayer, BossTagillaMainLayer, the Gluhar hierarchy) that may outrank the follow
    /// layer, so they would spawn as squadmates that hold their own ground instead of following.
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

            /// <summary>BaseBrain.ShortName() for this role's strategy.</summary>
            public string Brain { get; }

            public bool IsPmc { get; }
        }

        private static readonly Dictionary<CompanionRole, RoleInfo> _roles = new Dictionary<CompanionRole, RoleInfo>
        {
            [CompanionRole.PmcBear]        = new RoleInfo("pmcBEAR", "PmcBear", true),
            [CompanionRole.PmcUsec]        = new RoleInfo("pmcUSEC", "PmcUsec", true),
            [CompanionRole.Scav]           = new RoleInfo("assault", "Assault", false),
            [CompanionRole.CrazedScav]     = new RoleInfo("cursedAssault", "CursAssault", false),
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

        /// <summary>
        /// Every brain the follow layer must attach to. Registering all of them unconditionally is
        /// safe: the layer's IsActive() returns false for any bot that isn't one of ours, so other
        /// scavs and guards in the raid are unaffected regardless of what roles you picked.
        /// </summary>
        public static List<string> AllBrains()
        {
            return _roles.Values.Select(r => r.Brain).Distinct().ToList();
        }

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
