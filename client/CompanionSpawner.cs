using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using Newtonsoft.Json;
using SPT.Common.Http;
using UnityEngine;

namespace soloSquadmate
{
    internal static class CompanionSpawner
    {
        private const string GenerateRoute = "/singleplayer/solosquadmate/generateCompanions";

        public static IReadOnlyList<BotOwner> Companions => _companions;
        public static Player? Boss { get; private set; }

        private static readonly List<BotOwner> _companions = new List<BotOwner>();

        /// <summary>
        /// Profile ids of every companion spawned this raid, including dead ones.
        /// <para>
        /// <see cref="RemoveCompanion"/> drops a companion from <see cref="Companions"/> the moment
        /// it dies, which is exactly when its corpse appears — so anything that has to recognise a
        /// dead squadmate cannot use that list. This set is only cleared by
        /// <see cref="ResetForNewRaid"/>.
        /// </para>
        /// </summary>
        private static readonly HashSet<string> _companionProfileIds =
            new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// True if this profile id belongs to a companion spawned this raid, alive or dead.
        /// </summary>
        public static bool IsCompanionProfile(string? profileId)
        {
            return !string.IsNullOrEmpty(profileId) && _companionProfileIds.Contains(profileId!);
        }

        /// <summary>
        /// Companions that spawned as one of the boss roles. Tracked separately from
        /// <see cref="_companionProfileIds"/> because their corpses are sealed and ordinary allies'
        /// are not, and by the time a corpse is being classified the bot is dead and off
        /// <see cref="Companions"/> - so the decision cannot be made by looking the bot up.
        /// Cleared with everything else by <see cref="ResetForNewRaid"/>.
        /// </summary>
        private static readonly HashSet<string> _bossCompanionProfileIds =
            new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// True if this profile id belongs to an ally that spawned as a boss role this raid.
        /// </summary>
        public static bool IsBossCompanionProfile(string? profileId)
        {
            return !string.IsNullOrEmpty(profileId) && _bossCompanionProfileIds.Contains(profileId!);
        }

        private static bool _spawnRequested;
        private static int _requestedCount;

        /// <summary>
        /// BepInEx plugins persist for the whole game process, so static state must be
        /// cleared explicitly at the start of each new raid or a second raid would never
        /// spawn companions (TrySpawnCompanions would keep seeing the previous ones).
        /// </summary>
        /// <summary>
        /// Drops an ally from squad tracking, so threat sharing and the indicator shim stop
        /// treating it as active.
        /// </summary>
        public static void RemoveCompanion(BotOwner companion)
        {
            if (companion == null)
            {
                return;
            }

            _companions.Remove(companion);
            DynamicMapsIntegration.RemoveMarkerFor(companion);
        }

        /// <summary>
        /// Drops dead allies from tracking. This used to be the stuck watchdog's job; the watchdog
        /// is gone but the reaping is not optional - <see cref="Companions"/> is iterated every
        /// frame by threat sharing and by the indicator shim, and without this it accumulates
        /// corpses for the rest of the raid.
        /// </summary>
        public static void ReapDead()
        {
            for (int i = _companions.Count - 1; i >= 0; i--)
            {
                BotOwner companion = _companions[i];

                // == null rather than ?. throughout: a destroyed Unity object is not real-null, so
                // ?. would walk straight into it. This runs every frame, teardown included.
                bool dead = companion == null || companion.IsDead;

                if (!dead)
                {
                    Player player = companion.GetPlayer;
                    dead = player == null || player.HealthController?.IsAlive == false;
                }

                if (!dead)
                {
                    continue;
                }

                string name = companion?.Profile?.Nickname ?? "Ally";
                _companions.RemoveAt(i);
                if (companion != null)
                {
                    DynamicMapsIntegration.RemoveMarkerFor(companion);
                }

                Plugin.Log?.LogInfo($"[SoloSquadmate] Ally '{name}' died; removing from squad tracking.");
            }
        }

        public static void ResetForNewRaid()
        {
            _spawnRequested = false;
            _requestedCount = 0;
            _companions.Clear();
            _companionProfileIds.Clear();
            _bossCompanionProfileIds.Clear();
            Boss = null;
            CompanionHighlight.Instance.Reset();
            CompanionThreatSharing.Reset();
            SainAllyCheck.Reset();
        }

        public static void TrySpawnCompanions(Player localPlayer, BotsController controller)
        {
            if (!Plugin.Enabled.Value || _spawnRequested || _companions.Count > 0)
            {
                return;
            }

            if (localPlayer == null || controller?.BotSpawner == null)
            {
                return;
            }

            // Scav-side allegiance rules differ from PMC side and aren't handled by this
            // simplified spawner yet; only spawn companions for PMC raids for now.
            if (localPlayer.Side != EPlayerSide.Bear && localPlayer.Side != EPlayerSide.Usec)
            {
                Plugin.Log?.LogInfo("[SoloSquadmate] Skipping companion spawn: non-PMC raid.");
                return;
            }

            _spawnRequested = true;
            Boss = localPlayer;
            _requestedCount = Mathf.Clamp(Plugin.CompanionCount.Value, 1, 4);
            CompanionThreatSharing.HookBoss(localPlayer);

            SpawnAllAsync(localPlayer, controller).ContinueWith(t =>
            {
                if (t.IsFaulted)
                {
                    Plugin.Log?.LogError("[SoloSquadmate] Companion spawn failed");
                    Plugin.Log?.LogError(t.Exception);
                }
            });
        }

        private static async Task SpawnAllAsync(Player localPlayer, BotsController controller)
        {
            Profile[] profiles = await FetchCompanionProfiles(localPlayer.Side, _requestedCount);
            if (profiles.Length == 0)
            {
                Plugin.Log?.LogError(
                    "[SoloSquadmate] No companion profiles returned. Is the SoloSquadmate server mod installed "
                        + "in SPT_Runtime/user/mods and the server restarted?");
                return;
            }

            foreach (Profile profile in profiles)
            {
                await SpawnCompanion(controller, localPlayer, profile);
            }
        }

        /// <summary>
        /// The client cannot deserialize a raw server payload straight into EFT.Profile -
        /// its only constructor takes a ProfileDescriptor, so Newtonsoft has to build that
        /// descriptor first and the Profile is constructed from it explicitly.
        /// </summary>
        private static async Task<Profile[]> FetchCompanionProfiles(EPlayerSide side, int count)
        {
            try
            {
                // One role per companion, resolved here rather than server-side because
                // "Match Player" depends on the local player's faction.
                bool playerIsBear = side == EPlayerSide.Bear;
                string[] roles = Enumerable.Range(0, count)
                    .Select(i => CompanionRoles.SpawnTypeFor(CompanionRoles.ForIndex(i), playerIsBear))
                    .ToArray();

                string body = JsonConvert.SerializeObject(new
                {
                    Side = side.ToString(),
                    Difficulty = Plugin.Difficulty.Value.ToString(),
                    Count = count,
                    Roles = roles,
                });

                Plugin.Log?.LogInfo($"[SoloSquadmate] Requesting companions as: {string.Join(", ", roles)}");

                string response = await RequestHandler.PostJsonAsync(GenerateRoute, body);
                if (string.IsNullOrWhiteSpace(response))
                {
                    return Array.Empty<Profile>();
                }

                ProfileDescriptor[]? descriptors = JsonConvert.DeserializeObject<ProfileDescriptor[]>(response);
                if (descriptors == null || descriptors.Length == 0)
                {
                    return Array.Empty<Profile>();
                }

                Profile[] profiles = descriptors.Select(descriptor => new Profile(descriptor)).ToArray();

                // Bundles for the bot's gear must be in memory before the bot is activated.
                foreach (Profile profile in profiles)
                {
                    await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(
                        ObjectsFactory.PoolsCategory.Raid,
                        ObjectsFactory.AssemblyType.Local,
                        profile.GetAllPrefabPaths(false).ToArray(),
                        Diz.Jobs.JobYieldPriority.Immediate,
                        new Progress<InitLevelProgress>(),
                        default);
                }

                return profiles;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError("[SoloSquadmate] Failed to fetch companion profiles from the server mod.");
                Plugin.Log?.LogError(ex.ToString());
                return Array.Empty<Profile>();
            }
        }

        private static async Task SpawnCompanion(BotsController controller, Player localPlayer, Profile profile)
        {
            BotSpawner botSpawner = controller.BotSpawner;
            var botCreator = botSpawner._botCreator;
            if (botCreator == null)
            {
                Plugin.Log?.LogError("[SoloSquadmate] BotCreator unavailable; cannot spawn companion.");
                return;
            }

            // Spawning directly at the player's position is what removes the need for the
            // fragile post-spawn teleport that used to leave companions stuck in place.
            Vector3 position = OffsetAroundBoss(localPlayer.Position, _companions.Count, _requestedCount);

            BotZone zone = botSpawner.GetClosestZone(position, out _);
            if (zone == null)
            {
                Plugin.Log?.LogError("[SoloSquadmate] No bot zone near the player; cannot spawn companion.");
                return;
            }

            var closestGroupPoint = controller.CoversData.GetClosest(position);
            var corePoint = closestGroupPoint?.CorePointInGame;
            if (corePoint == null)
            {
                Plugin.Log?.LogError("[SoloSquadmate] No AI core point near the player; cannot spawn companion.");
                return;
            }

            WildSpawnType role = profile.Info.Settings.Role;
            BotDifficulty difficulty = profile.Info.Settings.BotDifficulty;

            var spawnParams = new BotSpawnParams
            {
                ShallBeGroup = new ShallBeGroupParams(true, false, _requestedCount + 1),
                Id_spawn = "SoloSquadmate",
            };

            var profileData = new GetProfileDataParams(localPlayer.Side, role, difficulty, _requestedCount + 1, spawnParams);
            BotCreationData creationData = await BotCreationData.Create(profileData, botCreator, 0, botSpawner);
            creationData.AddProfile(profile);
            creationData.AddPosition(position, corePoint.Id);

            Func<BotOwner, BotZone, BotsGroup> groupAction = (bot, botZone) =>
                BuildFriendlyGroup(bot, botZone, localPlayer, botSpawner, controller);

            Action<BotOwner> onActivate = owner =>
            {
                try
                {
                    var stopwatch = new Stopwatch();
                    stopwatch.Start();
                    botSpawner.ActivateBotCallback(owner, creationData, null, true, stopwatch);

                    FinalizeCompanion(owner, localPlayer);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError("[SoloSquadmate] Companion activation failed");
                    Plugin.Log?.LogError(ex);
                }
            };

            botSpawner._inSpawnProcess++;
            try
            {
                await botCreator.ActivateBot(
                    profile,
                    new PositionNote(position, creationData.GetPosition().CorePointId, true),
                    zone,
                    true,
                    groupAction,
                    onActivate,
                    new CancellationToken());
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError("[SoloSquadmate] ActivateBot threw while spawning a companion");
                Plugin.Log?.LogError(ex);
            }
            finally
            {
                botSpawner._inSpawnProcess = Mathf.Max(0, botSpawner._inSpawnProcess - 1);
            }
        }

        /// <summary>
        /// Puts the companion in the player's own bot group and marks the player as an
        /// ally, so it never treats them as a target regardless of other bot-AI mods.
        /// </summary>
        private static BotsGroup BuildFriendlyGroup(
            BotOwner bot,
            BotZone botZone,
            Player localPlayer,
            BotSpawner botSpawner,
            BotsController controller)
        {
            ApplyGroupId(bot, localPlayer);

            if (localPlayer.BotsGroup != null)
            {
                bot.Boss.IamBoss = false;
                localPlayer.BotsGroup.AddMember(bot, false);
                return localPlayer.BotsGroup;
            }

            var enemies = botSpawner.GetBotEnemiesList(bot).ToList();
            var botsGroup = new BotsGroup(
                botZone,
                Singleton<IBotGame>.Instance,
                bot,
                enemies,
                botSpawner._deadBodiesController,
                botSpawner._allPlayers,
                true);

            botsGroup.RemoveEnemy(localPlayer);
            botsGroup.AddAlly(localPlayer);

            botSpawner.Groups.AddNoKey(botsGroup, botZone);
            botsGroup.AddMember(bot, false);
            localPlayer.BotsGroup = botsGroup;

            return botsGroup;
        }

        private static void FinalizeCompanion(BotOwner bot, Player boss)
        {
            try
            {
                bot.Memory.DeleteInfoAboutEnemy(boss);
                bot.Memory.IsPeace = true;
                bot.GetPlayer.ActiveHealthController.RestoreFullHealth();

                ApplyGroupId(bot, boss);

                // No CompanionTuning here any more. It used to override aggro range, looting and
                // self-care on the spawned bot; those are exactly the decisions SAIN is now left
                // to make from its own settings, and overriding them behind its back was the
                // opposite of "SAIN drives the ally".

                if (!_companions.Contains(bot))
                {
                    _companions.Add(bot);
                }

                // Deferred: SAIN attaches its component from its own spawn controller, which may
                // not have run yet.
                SainAllyCheck.Queue(bot);

                // Recorded separately from _companions because that list loses the bot on death,
                // which is the moment its corpse needs to be recognisable as an ally's.
                string? profileId = bot.Profile?.Id;
                if (!string.IsNullOrEmpty(profileId))
                {
                    _companionProfileIds.Add(profileId!);

                    // Recorded now, while the bot is alive and its spawn type is readable. A boss
                    // ally's corpse is sealed, so this has to survive the bot itself.
                    if (CompanionRoles.IsBossSpawnType(bot.Profile?.Info?.Settings?.Role.ToString()))
                    {
                        _bossCompanionProfileIds.Add(profileId!);
                    }
                }

                Plugin.Log?.LogInfo(
                    $"[SoloSquadmate] Companion '{bot.Profile?.Nickname}' ready ({_companions.Count}/{_requestedCount}) "
                        + $"level={bot.Profile?.Info?.Level} groupId='{bot.GetPlayer?.GroupId}'");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError("[SoloSquadmate] Failed to finalize companion");
                Plugin.Log?.LogError(ex);
            }
        }

        /// <summary>
        /// Other mods identify teammates by comparing Player.GroupId (which reads
        /// Profile.Info.GroupId) against the main player's. Sharing an id is what makes
        /// companions register as squadmates for things like footstep/indicator filtering.
        /// A solo raid can leave the player's own group id blank, in which case a shared
        /// synthetic one is assigned so the comparison has something to match on.
        /// </summary>
        private static void ApplyGroupId(BotOwner bot, Player boss)
        {
            if (!Tuning.ShareGroupId)
            {
                return;
            }

            try
            {
                if (bot.GetPlayer?.Profile?.Info == null || boss.Profile?.Info == null)
                {
                    return;
                }

                if (string.IsNullOrEmpty(boss.Profile.Info.GroupId))
                {
                    boss.Profile.Info.GroupId = "SoloSquadmate";
                }

                bot.GetPlayer.Profile.Info.GroupId = boss.Profile.Info.GroupId;
                bot.GetPlayer.Profile.Info.TeamId = boss.Profile.Info.TeamId;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate] Failed to sync companion group id.");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }

        /// <summary>
        /// Spreads multiple companions around the boss instead of stacking them all on
        /// the exact same point.
        /// </summary>
        private static Vector3 OffsetAroundBoss(Vector3 bossPosition, int index, int total)
        {
            if (total <= 1)
            {
                return bossPosition;
            }

            const float radius = 2.5f;
            float angle = index * (360f / total) * Mathf.Deg2Rad;
            Vector3 offset = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;
            return bossPosition + offset;
        }
    }
}
