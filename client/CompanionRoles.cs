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

        // ---- Bosses -------------------------------------------------------------------
        // Added in 0.3.0. They were excluded while a follow layer existed, because their
        // dedicated combat layers outranked it and they would have refused to follow. With SAIN
        // driving there is no layer to outrank. Every one below has a brain in SAIN's own EBrain
        // enum, which is what decides whether SAIN takes the bot at all.
        Reshala,
        Gluhar,
        Killa,
        Tagilla,
        Sanitar,
        Shturman,
        Kaban,
        Kolontay,
        Partisan,
        CultistPriest,

        // The Goons. Spawned individually - picking one gets you that one, not the trio.
        Knight,
        BigPipe,
        BirdEye,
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
    /// True bosses joined the table in 0.3.0. They were excluded while a follow layer existed,
    /// because their dedicated combat layers (BossKillaLayer, BossTagillaMainLayer, the Gluhar
    /// hierarchy) outranked it; with no follow layer to outrank, nothing structural stops them.
    /// Whether the Random pool may roll one is the "Random Includes Bosses" toggle - picking a
    /// boss explicitly for a slot always works regardless of it.
    /// </summary>
    internal static class CompanionRoles
    {
        private sealed class RoleInfo
        {
            public RoleInfo(string spawnType, string brain, bool isPmc, bool isBoss = false)
            {
                SpawnType = spawnType;
                Brain = brain;
                IsPmc = isPmc;
                IsBoss = isBoss;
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

            /// <summary>
            /// Whether the Random pool may roll this role, subject to the "Random Includes Bosses"
            /// toggle. Only affects Random - a boss chosen explicitly for a slot always spawns.
            /// </summary>
            public bool IsBoss { get; }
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

            // Bosses. Spawn types verified against EFT.WildSpawnType in the live 4.1.2 assembly;
            // brain names verified against SAIN's own EBrain enum, so SAIN covers every one.
            //
            // bossZryachiy is deliberately absent even though the spawn type exists: SAIN has no
            // Zryachiy brain, so it would destroy its component for that bot and the ally would
            // silently drop to vanilla AI - the exact failure SainAllyCheck was written to catch.
            [CompanionRole.Reshala]        = new RoleInfo("bossBully", "BossBully", false, isBoss: true),
            [CompanionRole.Gluhar]         = new RoleInfo("bossGluhar", "BossGluhar", false, isBoss: true),
            [CompanionRole.Killa]          = new RoleInfo("bossKilla", "Killa", false, isBoss: true),
            [CompanionRole.Tagilla]        = new RoleInfo("bossTagilla", "Tagilla", false, isBoss: true),
            [CompanionRole.Sanitar]        = new RoleInfo("bossSanitar", "BossSanitar", false, isBoss: true),
            [CompanionRole.Shturman]       = new RoleInfo("bossKojaniy", "BossKojaniy", false, isBoss: true),
            [CompanionRole.Kaban]          = new RoleInfo("bossBoar", "BossBoar", false, isBoss: true),
            [CompanionRole.Kolontay]       = new RoleInfo("bossKolontay", "BossKolontay", false, isBoss: true),
            [CompanionRole.Partisan]       = new RoleInfo("bossPartisan", "BossPartisan", false, isBoss: true),
            [CompanionRole.CultistPriest]  = new RoleInfo("sectantPriest", "SectantPriest", false, isBoss: true),
            [CompanionRole.Knight]         = new RoleInfo("bossKnight", "Knight", false, isBoss: true),
            [CompanionRole.BigPipe]        = new RoleInfo("followerBigPipe", "BigPipe", false, isBoss: true),
            [CompanionRole.BirdEye]        = new RoleInfo("followerBirdEye", "BirdEye", false, isBoss: true),
        };

        /// <summary>
        /// Every brain the follow layer must attach to. BigBrain attaches by brain name, so a role
        /// missing here produces an ally that is friendly and then never comes back to you.
        /// Registering the full set unconditionally is safe: the layer's IsActive() rejects any bot
        /// that is not one of ours, so the scavs, guards and bosses already in the raid are
        /// untouched regardless of which roles you picked.
        ///
        /// This includes the boss brains. A boss ally is subject to the same leash as any other.
        /// </summary>
        public static List<string> AllBrains()
        {
            return _roles.Values.Select(r => r.Brain).Distinct().ToList();
        }

        /// <summary>
        /// Whether a WildSpawnType name is one of the boss roles this mod can spawn an ally as.
        ///
        /// Keyed off the spawn type rather than the configured <see cref="CompanionRole"/> because
        /// the caller is working from a bot that already exists: by the time an ally's corpse has
        /// to be classified, the slot that produced it may have been a Random roll, and nothing
        /// records which slot a given bot came from. The spawn type is on the bot itself.
        /// </summary>
        public static bool IsBossSpawnType(string? spawnType)
        {
            if (string.IsNullOrEmpty(spawnType))
            {
                return false;
            }

            foreach (RoleInfo info in _roles.Values)
            {
                if (info.IsBoss && string.Equals(info.SpawnType, spawnType, System.StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static readonly System.Random _rng = new System.Random();

        /// <summary>
        /// Resolves a configured role to a concrete one. Called once per companion at spawn, so a
        /// Random slot is rolled fresh each raid and independently of the other slots.
        ///
        /// The pool is flat within whatever it contains, so what Random means depends on the
        /// "Random Includes Bosses" toggle: 25 roles of which 13 are bosses when it is on, or the
        /// original 12 when it is off. Left unweighted either way, because a weighting would be a
        /// rule the config could not show you - the toggle is the honest version of that choice.
        ///
        /// The toggle governs Random only. A boss set explicitly on a slot always spawns.
        /// </summary>
        public static CompanionRole Resolve(CompanionRole role)
        {
            if (role != CompanionRole.Random)
            {
                return role;
            }

            bool allowBosses = Plugin.RandomIncludesBosses == null || Plugin.RandomIncludesBosses.Value;

            // MatchPlayer is absent from the table, so the roll only ever lands on a concrete role.
            List<CompanionRole> pool = _roles
                .Where(entry => allowBosses || !entry.Value.IsBoss)
                .Select(entry => entry.Key)
                .ToList();

            // Cannot happen with the current table - excluding bosses still leaves twelve - but a
            // future edit that made it possible would otherwise throw inside a spawn callback,
            // where the failure would surface as "no allies spawned" with no obvious cause.
            if (pool.Count == 0)
            {
                pool = _roles.Keys.ToList();
            }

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
