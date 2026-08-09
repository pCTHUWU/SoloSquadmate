using System;
using System.Collections.Generic;
using EFT;
using EFT.Communications;
using UnityEngine;
using UnityEngine.AI;

namespace soloSquadmate
{
    /// <summary>
    /// Watches companions for the two states nothing else notices: dying (so they stop
    /// being tracked and you're told), and getting wedged on geometry (so they don't spend
    /// the rest of the raid walking into a wall).
    /// </summary>
    internal static class CompanionWatchdog
    {
        private sealed class MovementRecord
        {
            public Vector3 LastPosition;
            public float LastProgressAt;
            public float LastRepathAt;
            public int RecoveryAttempts;

            /// <summary>Closest the companion has got to the player since it last made real progress.</summary>
            public float BestDistanceToBoss;
        }

        private const float CheckInterval = 1f;

        /// <summary>Movement below this over the stuck window counts as no progress.</summary>
        private const float ProgressDistance = 1.5f;

        /// <summary>
        /// How much closer to the player a companion must get for the movement to count as
        /// progress rather than shuffling. Displacement alone is not enough - see CheckStuck.
        /// </summary>
        private const float ClosingDistance = 2f;

        /// <summary>How long a companion must fail to make progress before it counts as stuck.</summary>
        private const float StuckSeconds = 6f;

        /// <summary>Minimum gap between recovery attempts on the same companion.</summary>
        private const float RecoveryCooldown = 5f;

        /// <summary>
        /// Re-pathing is tried this many times before falling back to a teleport. Higher than it
        /// looks: before the closing-distance fix, escalation almost never got past the first
        /// attempt, so in practice a companion was re-pathed indefinitely and rarely teleported.
        /// Now that attempts actually accumulate, this needs enough patience to let a genuine
        /// detour around geometry finish before resorting to the teleport.
        /// </summary>
        private const int RepathAttemptsBeforeTeleport = 3;

        private static readonly Dictionary<string, MovementRecord> _movement = new Dictionary<string, MovementRecord>(StringComparer.Ordinal);
        private static readonly HashSet<string> _announcedDead = new HashSet<string>(StringComparer.Ordinal);

        private static float _nextCheckAt;

        public static void Reset()
        {
            _movement.Clear();
            _announcedDead.Clear();
            _nextCheckAt = 0f;
        }

        public static void Tick()
        {
            if (Time.time < _nextCheckAt)
            {
                return;
            }

            _nextCheckAt = Time.time + CheckInterval;

            Player? boss = CompanionSpawner.Boss;
            if (boss == null)
            {
                return;
            }

            try
            {
                ReapDeadCompanions();

                if (Plugin.StuckRecovery.Value)
                {
                    foreach (BotOwner companion in CompanionSpawner.Companions)
                    {
                        CheckStuck(companion, boss);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Companion watchdog failed.");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }

        /// <summary>
        /// Dead companions were previously left in the tracked list forever, which left a
        /// stale marker on the map and made every other system re-check IsDead defensively.
        /// </summary>
        private static void ReapDeadCompanions()
        {
            List<BotOwner> dead = new List<BotOwner>();

            foreach (BotOwner companion in CompanionSpawner.Companions)
            {
                if (companion == null || companion.IsDead || companion.GetPlayer?.HealthController?.IsAlive == false)
                {
                    dead.Add(companion);
                }
            }

            foreach (BotOwner companion in dead)
            {
                string name = companion?.Profile?.Nickname ?? "Companion";
                string id = companion?.ProfileId ?? name;

                if (_announcedDead.Add(id))
                {
                    Announce($"{name} is down.", ENotificationIconType.Alert);
                    Plugin.Log?.LogInfo($"[SoloSquadmate:dev] Companion '{name}' died; removing from squad tracking.");
                }

                _movement.Remove(id);
                CompanionSpawner.RemoveCompanion(companion);
            }
        }

        private static void CheckStuck(BotOwner companion, Player boss)
        {
            if (companion == null || companion.IsDead || companion.BotState != EBotState.Active || companion.Mover == null)
            {
                return;
            }

            string id = companion.ProfileId;
            if (string.IsNullOrEmpty(id))
            {
                return;
            }

            Vector3 position = companion.Position;
            float distanceToBoss = Vector3.Distance(position, boss.Position);

            if (!_movement.TryGetValue(id, out MovementRecord record))
            {
                _movement[id] = new MovementRecord
                {
                    LastPosition = position,
                    LastProgressAt = Time.time,
                    BestDistanceToBoss = distanceToBoss,
                };
                return;
            }

            // Only bots that should be travelling count as stuck. One standing near the
            // player is deliberately stationary, and so is one holding an angle in a
            // firefight - treating that as stuck would drag it out of a fight it's winning.
            //
            // The threshold has to be the follow layer's *start* distance, not its stop
            // distance. Inside the leash a companion is deliberately free to patrol and take
            // cover on its own, and the follow layer is not trying to bring it anywhere - so
            // measuring it against the stop distance flagged perfectly normal wandering as
            // stuck every few seconds. That mismatch produced 91 re-paths in one raid, split
            // evenly across both companions, which is what ruled out "one bot in a bad spot".
            bool inCombat = companion.Memory?.HaveEnemy == true;
            bool shouldBeMoving = distanceToBoss > Plugin.StartFollowDistance.Value && !inCombat;
            if (!shouldBeMoving)
            {
                record.LastPosition = position;
                record.LastProgressAt = Time.time;
                record.BestDistanceToBoss = distanceToBoss;
                record.RecoveryAttempts = 0;
                return;
            }

            // BestDistanceToBoss is a floor, so without this it ratchets: once a companion has
            // stood next to you it records a tiny best distance, and when you then run off it can
            // never "close" again until it is nearer than that historical best. Every ordinary
            // return trip therefore looked like total failure and escalated straight to a
            // teleport - 23 of them in one raid. Re-baselining when the gap grows keeps the test
            // measuring this trip rather than the whole raid. The stuck clock is deliberately not
            // reset here: a companion wedged while you walk away must still escalate.
            if (distanceToBoss > record.BestDistanceToBoss)
            {
                record.BestDistanceToBoss = distanceToBoss;
            }

            // Displacement on its own is not progress. A companion wedged on a doorframe shuffles
            // back and forth well past ProgressDistance without ever getting nearer, and the
            // re-path itself supplies that nudge - so treating movement as progress reset the
            // escalation counter every cycle and the bot ping-ponged between stuck and nudged
            // instead of ever being recovered. Progress is closing the gap to the player, which is
            // what coming back actually means.
            bool moved = Vector3.Distance(record.LastPosition, position) > ProgressDistance;
            bool closing = distanceToBoss < record.BestDistanceToBoss - ClosingDistance;

            if (moved && closing)
            {
                record.LastPosition = position;
                record.LastProgressAt = Time.time;
                record.BestDistanceToBoss = distanceToBoss;
                record.RecoveryAttempts = 0;
                return;
            }

            if (moved)
            {
                // Moving but not closing. Keep the position current so the displacement test stays
                // meaningful next tick, but leave the stuck clock running so escalation happens.
                record.LastPosition = position;
            }

            if (Time.time - record.LastProgressAt < StuckSeconds ||
                Time.time - record.LastRepathAt < RecoveryCooldown)
            {
                return;
            }

            record.LastRepathAt = Time.time;
            record.RecoveryAttempts++;

            string name = companion.Profile?.Nickname ?? "Companion";

            if (record.RecoveryAttempts <= RepathAttemptsBeforeTeleport)
            {
                TryRepath(companion, boss, name, record.RecoveryAttempts);
                return;
            }

            if (TryTeleportToBoss(companion, boss))
            {
                Plugin.Log?.LogInfo($"[SoloSquadmate:dev] Companion '{name}' was stuck; teleported to you as a last resort.");
                record.LastPosition = companion.Position;
                record.LastProgressAt = Time.time;
                record.BestDistanceToBoss = Vector3.Distance(companion.Position, boss.Position);
                record.RecoveryAttempts = 0;
            }
        }

        private static void TryRepath(BotOwner companion, Player boss, string name, int attempt)
        {
            try
            {
                companion.Mover.RecalcWay();
                companion.GoToPoint(boss.Position, true, 2f, false, false);
                Plugin.Log?.LogInfo($"[SoloSquadmate:dev] Companion '{name}' appears stuck; re-pathing (attempt {attempt}).");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[SoloSquadmate:dev] Re-path for '{name}' failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Last-resort recovery. The destination is validated against the navmesh before
        /// anything moves, and any failure rolls the bot back - a companion left moved but
        /// unlinked from the navmesh walks in place forever, which is worse than stuck.
        /// </summary>
        private static bool TryTeleportToBoss(BotOwner companion, Player boss)
        {
            if (!NavMesh.SamplePosition(boss.Position, out NavMeshHit hit, 5f, NavMesh.AllAreas))
            {
                return false;
            }

            Vector3 origin = companion.Position;

            try
            {
                MoveAndRelink(companion, hit.position);
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[SoloSquadmate:dev] Stuck-recovery teleport failed, restoring position: {ex.Message}");

                try
                {
                    MoveAndRelink(companion, origin);
                }
                catch
                {
                    // Nothing further we can safely do.
                }

                return false;
            }
        }

        private static void MoveAndRelink(BotOwner bot, Vector3 position)
        {
            bot.StopMove();
            bot.Mover.AllowTeleport();
            bot.GetPlayer.Teleport(position, true);
            bot.Mover._lastGoodCastPoint = position;
            bot.Mover._prevSuccessLinkedFrom = position;
            bot.Mover._prevLinkPos = position;
            bot.Mover.PositionOnWayInner = position;
            bot.Mover._lastGoodCastPointTime = Time.time;
            bot.Mover._prevPosLinkedTime = 0f;
            bot.Mover.SetPlayerToNavMesh(position);
            bot.Mover.RecalcWay();
        }

        private static void Announce(string message, ENotificationIconType icon)
        {
            if (!Plugin.NotifyCompanionDeath.Value)
            {
                return;
            }

            try
            {
                NotificationManager.DisplayMessageNotification(
                    $"[Squad] {message}",
                    ENotificationDurationType.Default,
                    icon,
                    Color.cyan);
            }
            catch (Exception ex)
            {
                // Notification UI isn't guaranteed to exist at every point in a raid.
                Plugin.Log?.LogWarning($"[SoloSquadmate:dev] Could not display notification: {ex.Message}");
            }
        }
    }
}
