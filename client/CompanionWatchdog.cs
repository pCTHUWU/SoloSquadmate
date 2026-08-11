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

            /// <summary>
            /// Where the companion stood when progress was last credited. Distinct from
            /// <see cref="LastPosition"/>, which tracks the previous tick: net ground covered has to
            /// be measured across the whole stuck window, because that is the only span over which
            /// shuffling and travelling look different.
            /// </summary>
            public Vector3 ProgressAnchor;

            /// <summary>
            /// Least distance left on the companion's *own* path since it last made real progress.
            /// Gap-to-player cannot tell a wedged companion from one chasing a player who keeps
            /// outpacing it; the path's remaining distance can, because it is measured against a
            /// destination that does not run away. <see cref="NoPathDistance"/> means "no path yet".
            /// </summary>
            public float BestDistDestination = NoPathDistance;

            /// <summary>
            /// <c>BotMover.LastPathSetTime</c> for the path <see cref="BestDistDestination"/> was
            /// measured on. A replaced path is a different route with a different length, so
            /// comparing across the two would let the re-path we just issued look like progress and
            /// reset the escalation - the ping-pong the displacement test above already ran into.
            /// </summary>
            public float PathSetAt = float.NaN;
        }

        /// <summary>Sentinel for "we have not seen a usable path distance yet".</summary>
        private const float NoPathDistance = float.MaxValue;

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

        /// <summary>How much the path's remaining distance must fall to count as real progress.</summary>
        private const float PathProgressDistance = 1f;

        /// <summary>
        /// Net ground a companion must cover across the stuck window to count as travelling.
        ///
        /// Sized off what the two states actually do over <see cref="StuckSeconds"/>: a bot on foot
        /// covers 12-30m in six seconds, while one wedged on geometry stays inside a couple of
        /// metres of where it started no matter how long it shuffles. 8m sits clear of both.
        /// </summary>
        private const float TravelDistance = 8f;

        /// <summary>
        /// Re-pathing is tried this many times before falling back to a teleport.
        ///
        /// Was 3, to leave room for a genuine detour around geometry to finish. That patience is no
        /// longer needed here: path progress now counts as progress, so a companion actually walking
        /// a detour is never flagged in the first place and never spends attempts. What reaches this
        /// counter is a companion whose path is not advancing, and re-pathing that to the same
        /// destination is what already failed. Observed 2026-08-10 on Customs: both escalations that
        /// reached the teleport burned all three re-paths first, ~21s of standing still.
        /// </summary>
        private const int RepathAttemptsBeforeTeleport = 2;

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

                if (Tuning.StuckRecovery)
                {
                    foreach (BotOwner companion in CompanionSpawner.Companions)
                    {
                        CheckStuck(companion, boss);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate] Companion watchdog failed.");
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
                    Plugin.Log?.LogInfo($"[SoloSquadmate] Companion '{name}' died; removing from squad tracking.");

                    // Before RemoveCompanion drops it from tracking, while the body is fresh.
                    CompanionCorpseDiagnostics.ReportOnDeath(companion, name);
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
                    ProgressAnchor = position,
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
                record.ProgressAnchor = position;
                record.LastProgressAt = Time.time;
                record.BestDistanceToBoss = distanceToBoss;
                record.BestDistDestination = NoPathDistance;
                record.PathSetAt = float.NaN;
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

            // ...except gap-to-player is measured against something that moves. A companion pathing
            // perfectly well behind a player who keeps outpacing it never closes, and was flagged
            // every StuckSeconds for the whole chase - 15 episodes across two companions on Customs,
            // while SRB's roaming bots on the same map recorded 4. So a path that is genuinely
            // advancing counts as progress on its own: the destination it is measured against is
            // fixed, which is exactly what the player is not. A wedged companion still escalates,
            // because it holds a path whose remaining distance stops falling.
            bool hasPath = TryGetPathDistance(companion, out float distDestination, out float pathSetAt);

            // Only compare lengths measured on the same path. On a replaced path we re-baseline and
            // credit nothing this tick: otherwise the recovery re-path hands the companion a fresh,
            // possibly shorter route and the escalation resets forever, which is precisely how a
            // wedged bot used to avoid ever reaching the teleport that works.
            bool samePath = hasPath && record.PathSetAt.Equals(pathSetAt);
            bool pathAdvancing = samePath
                && record.BestDistDestination < NoPathDistance
                && distDestination < record.BestDistDestination - PathProgressDistance;

            // ...and that path test only fires while a *single* path survives two checks, which is
            // rarer than it looks: the follow layer retargets a moving player every few seconds, so
            // samePath is usually false and the baseline below is re-raised each time the route
            // grows. With closing already impossible against a player walking away, a companion
            // following perfectly well could be credited with nothing at all and escalated on a
            // timer - 27 stuck reports and 6 teleports across two raids on 2026-08-10, every single
            // one of them logged moving=True on a live path whose remaining distance was *rising*
            // (216m, 222m, 231m on one escalation: the gap growing because the player was faster).
            //
            // Net ground covered is the signal neither of the other two can supply, because it is
            // measured against neither the player nor a path - both of which move out from under
            // the test - but against where this companion itself stood when it was last credited.
            // Travelling and wedged separate cleanly over the stuck window. A companion walking the
            // wrong way is still not stuck, and teleporting it would be the wrong repair.
            bool travelled = Vector3.Distance(record.ProgressAnchor, position) > TravelDistance;

            if ((moved && closing) || pathAdvancing || travelled)
            {
                record.LastPosition = position;
                record.ProgressAnchor = position;
                record.LastProgressAt = Time.time;
                record.BestDistanceToBoss = distanceToBoss;
                record.BestDistDestination = hasPath ? distDestination : NoPathDistance;
                record.PathSetAt = hasPath ? pathSetAt : float.NaN;
                record.RecoveryAttempts = 0;
                return;
            }

            // Adopt the current path as the new baseline when it is a different one, or when it has
            // grown on the same route (the follow layer retargeting a player who moved). Raising the
            // floor keeps the test measuring this leg. Deliberately does not touch the stuck clock:
            // a companion wedged while you walk away must still escalate. Only a real path may set a
            // baseline - one with no path at all must not be handed a floor it can later "improve".
            if (hasPath && (!samePath || distDestination > record.BestDistDestination))
            {
                record.BestDistDestination = distDestination;
                record.PathSetAt = pathSetAt;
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

            string movementAtTeleport = DescribeMovement(companion);

            if (TryTeleportToBoss(companion, boss))
            {
                Plugin.Log?.LogInfo(
                    $"[SoloSquadmate] Companion '{name}' was stuck; teleported to you as a last resort. [{movementAtTeleport}]");
                record.LastPosition = companion.Position;
                record.ProgressAnchor = companion.Position;
                record.LastProgressAt = Time.time;
                record.BestDistanceToBoss = Vector3.Distance(companion.Position, boss.Position);
                record.BestDistDestination = NoPathDistance;
                record.PathSetAt = float.NaN;
                record.RecoveryAttempts = 0;
            }
        }

        /// <summary>
        /// Distance the companion still has to walk on its own path, or false when it has no live
        /// path to measure. Reading the mover can throw while a path is being rebuilt, and a
        /// diagnostic must never be the thing that breaks the watchdog.
        /// </summary>
        private static bool TryGetPathDistance(BotOwner companion, out float distDestination, out float pathSetAt)
        {
            distDestination = NoPathDistance;
            pathSetAt = float.NaN;

            try
            {
                BotMover mover = companion.Mover;
                if (mover == null || !mover.HasPathAndNoComplete)
                {
                    return false;
                }

                float remaining = mover.DistDestination;
                if (float.IsNaN(remaining) || float.IsInfinity(remaining))
                {
                    return false;
                }

                distDestination = remaining;
                pathSetAt = mover.LastPathSetTime;
                return true;
            }
            catch
            {
                distDestination = NoPathDistance;
                pathSetAt = float.NaN;
                return false;
            }
        }

        /// <summary>
        /// Why this companion was judged stuck, so a log line is evidence rather than an assertion.
        /// Reading these is what separates "wedged on geometry" from "chasing a moving player".
        /// </summary>
        private static string DescribeMovement(BotOwner companion)
        {
            try
            {
                BotMover mover = companion.Mover;
                if (mover == null)
                {
                    return "no mover";
                }

                string remaining = mover.HasPathAndNoComplete
                    ? $"{mover.DistDestination:F1}m left on path"
                    : "no live path";

                return $"moving={mover.IsMoving}, {remaining}";
            }
            catch (Exception ex)
            {
                return $"mover unreadable ({ex.GetType().Name})";
            }
        }

        private static void TryRepath(BotOwner companion, Player boss, string name, int attempt)
        {
            try
            {
                string movement = DescribeMovement(companion);
                companion.Mover.RecalcWay();
                companion.GoToPoint(boss.Position, true, 2f, false, false);
                Plugin.Log?.LogInfo(
                    $"[SoloSquadmate] Companion '{name}' appears stuck; re-pathing (attempt {attempt}). [{movement}]");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[SoloSquadmate] Re-path for '{name}' failed: {ex.Message}");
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
                Plugin.Log?.LogWarning($"[SoloSquadmate] Stuck-recovery teleport failed, restoring position: {ex.Message}");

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
            if (!Tuning.NotifyCompanionDeath)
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
                Plugin.Log?.LogWarning($"[SoloSquadmate] Could not display notification: {ex.Message}");
            }
        }
    }
}
