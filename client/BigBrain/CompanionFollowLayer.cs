using System;
using System.Collections.Generic;
using System.Linq;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace soloSquadmate.BigBrain
{
    /// <summary>
    /// Minimal BigBrain layer: only handles moving the companion back toward the player
    /// when idle and far away. Combat (including vanilla cover-seeking) is left entirely
    /// to the bot's normal brain layers, which already run when this layer is inactive.
    /// </summary>
    internal sealed class CompanionFollowLayer : CustomLayer
    {
        /// <summary>
        /// Used only when SAIN is absent. Above vanilla's combat layers on purpose, so a companion
        /// past the recall distance breaks off and comes back. With SAIN installed,
        /// <see cref="SainIntegration"/> replaces this with a value below SAIN's combat layers.
        /// </summary>
        private const float FollowLayerPriority = 70;

        private static bool _registered;

        public static void Register()
        {
            if (_registered)
            {
                return;
            }

            _registered = true;

            // Every brain any selectable role can spawn with, not just the PMC pair. BigBrain
            // attaches by brain name, so a role whose brain is missing here produces a companion
            // that is friendly and then ignores you entirely. Registering the full set costs
            // nothing: IsActive() rejects any bot that isn't one of ours, so the scavs and guards
            // already in the raid are untouched.
            var brains = CompanionRoles.AllBrains();
            try
            {
                int priority = SainIntegration.GetFollowLayerPriority((int)FollowLayerPriority);
                BrainManager.AddCustomLayer(typeof(CompanionFollowLayer), brains, priority);
                Plugin.Log?.LogInfo(
                    $"[SoloSquadmate] Follow layer registered for {brains.Count} brain(s) at priority {priority}.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError("[SoloSquadmate] Failed to register CompanionFollowLayer");
                Plugin.Log?.LogError(ex);
            }
        }

        private bool _wasFollowing;
        private bool _announcedRecall;

        public CompanionFollowLayer(BotOwner botOwner, int priority) : base(botOwner, priority)
        {
        }

        public override string GetName() => "soloSquadmate.Follow";

        public override bool IsActive()
        {
            if (BotOwner == null || BotOwner.BotState != EBotState.Active)
            {
                return false;
            }

            if (BotOwner.GetPlayer == null || !BotOwner.GetPlayer.HealthController.IsAlive)
            {
                return false;
            }

            if (!CompanionSpawner.Companions.Contains(BotOwner))
            {
                return false;
            }

            Player? boss = CompanionSpawner.Boss;
            if (boss == null || boss.HealthController == null || !boss.HealthController.IsAlive)
            {
                return false;
            }

            float sqrDist = (BotOwner.Position - boss.Position).sqrMagnitude;

            // Past the recall distance, getting back to the player outranks whatever fight
            // the companion is in - otherwise it will happily chase a target across the map
            // and leave the player alone.
            //
            // This only actually pulls the bot out of the engagement when this layer outranks the
            // combat layers, which is true against vanilla but NOT against SAIN: with SAIN
            // installed the layer registers below its combat layers on purpose, so SAIN keeps the
            // bot while it has an enemy and the recall applies once SAIN releases it. Returning
            // true here is still correct either way - it just may not win the arbitration.
            float recall = Mathf.Max(Plugin.RecallDistance.Value, Plugin.StartFollowDistance.Value);
            bool beyondRecall = sqrDist > recall * recall;

            bool inCombat = BotOwner.Memory != null && BotOwner.Memory.HaveEnemy;
            if (inCombat && !beyondRecall)
            {
                _announcedRecall = false;
                return false;
            }

            // Breaking off a fight should read as a deliberate regroup, not the bot losing
            // interest. Announced once per recall rather than every evaluation.
            if (inCombat && beyondRecall && !_announcedRecall)
            {
                _announcedRecall = true;
                CompanionCallouts.SayRegrouping(BotOwner);
            }

            // Hysteresis: once following starts the bot keeps closing until it reaches the
            // (smaller) stop distance, instead of disengaging the moment it crosses the
            // start distance. A narrow gap between the two makes the layer flick on and off
            // and the bot stutter, so the stop distance is forced meaningfully below start.
            float start = Plugin.StartFollowDistance.Value;

            // While the player is actually in a fight the leash tightens, so companions
            // close in and support instead of wandering their full radius. Without this a
            // companion can be 29m away doing nothing while the player is being shot.
            if (Tuning.CombatRegroup && !inCombat && CompanionThreatSharing.IsBossInCombat())
            {
                start = Mathf.Min(start, Tuning.CombatRegroupDistance);
            }

            float stop = Mathf.Min(Tuning.StopFollowDistance, start * 0.6f);
            float threshold = _wasFollowing ? stop : start;

            bool tooFar = sqrDist > threshold * threshold;
            _wasFollowing = tooFar;
            return tooFar;
        }

        public override Action GetNextAction()
        {
            return new Action(typeof(CompanionFollowLogic), "soloSquadmate.Follow");
        }

        public override bool IsCurrentActionEnding()
        {
            return !IsActive();
        }
    }

    internal sealed class CompanionFollowLogic : CustomLogic
    {
        /// <summary>
        /// Re-pathing every tick is what makes a follower stutter: each call restarts the
        /// bot's movement before it has made progress along the previous path. A new path
        /// is only requested once the player has actually moved away from the point the
        /// bot is already heading to.
        /// </summary>
        private const float RetargetDistance = 3f;

        /// <summary>Floor on how often a new path may be requested, for pathing cost.</summary>
        private const float MinRepathInterval = 0.4f;

        /// <summary>
        /// Sprint to close a big gap, then drop to a walk for the last stretch so the
        /// companion eases in rather than stopping dead at full speed.
        /// </summary>
        private const float SprintDistance = 20f;
        private const float ArriveDistance = 2f;

        private Vector3? _commandedTarget;
        private float _nextRepathAllowedAt;

        public CompanionFollowLogic(BotOwner botOwner) : base(botOwner)
        {
        }

        public override void Start()
        {
            base.Start();
            _commandedTarget = null;
            _nextRepathAllowedAt = 0f;
        }

        public override void Stop()
        {
            try
            {
                if (BotOwner?.Mover != null && BotOwner.Mover.Sprinting)
                {
                    BotOwner.Mover.Sprint(false, false);
                }
            }
            catch
            {
                // Bot may already be despawning; nothing useful to do.
            }

            _commandedTarget = null;
            base.Stop();
        }

        public override void Update(CustomLayer.ActionData data)
        {
            Player? boss = CompanionSpawner.Boss;
            if (boss == null || BotOwner?.Mover == null)
            {
                return;
            }

            try
            {
                Vector3 target = GetFormationSlot(boss);
                float distance = Vector3.Distance(BotOwner.Position, target);

                UpdateSprintState(distance);

                if (ShouldRequestNewPath(target))
                {
                    _nextRepathAllowedAt = Time.time + MinRepathInterval;

                    NavMeshPathStatus status = BotOwner.GoToPoint(target, true, ArriveDistance, false, false);
                    if (status != NavMeshPathStatus.PathInvalid)
                    {
                        _commandedTarget = target;
                    }
                }

                BotOwner.Steering.LookToMovingDirection();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError("[SoloSquadmate] CompanionFollowLogic.Update failed");
                Plugin.Log?.LogError(ex);
            }
        }

        /// <summary>
        /// Every companion pathing to the player's exact position makes them converge into
        /// a pile, which blocks doorways and lines of fire. Each one instead gets its own
        /// slot in a loose arc behind the player, rotated with the player's facing so the
        /// formation stays sensible as you turn.
        /// </summary>
        private Vector3 GetFormationSlot(Player boss)
        {
            if (!Tuning.UseFormation)
            {
                return boss.Position;
            }

            var companions = CompanionSpawner.Companions;
            int total = companions.Count;
            if (total <= 1)
            {
                return boss.Position;
            }

            int index = -1;
            for (int i = 0; i < total; i++)
            {
                if (ReferenceEquals(companions[i], BotOwner))
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                return boss.Position;
            }

            // Clamped below the stop distance so a slot never sits on the far side of the
            // player - otherwise a companion approaching from the front would run past you
            // to reach it.
            float spacing = Mathf.Clamp(Tuning.FormationSpacing, 2f, Tuning.StopFollowDistance);

            // Fan the slots across an arc behind the player rather than a full ring, so
            // companions don't try to stand in front of where you're shooting.
            const float arcDegrees = 140f;
            float step = total > 1 ? arcDegrees / (total - 1) : 0f;
            float angle = -arcDegrees * 0.5f + step * index;

            Vector3 behind = -boss.LookDirection;
            behind.y = 0f;
            if (behind.sqrMagnitude < 0.01f)
            {
                behind = -boss.Transform.forward;
                behind.y = 0f;
            }

            behind.Normalize();
            Vector3 offset = Quaternion.Euler(0f, angle, 0f) * behind * spacing;
            Vector3 slot = boss.Position + offset;

            // A slot inside a wall is worse than none; fall back to the player's position.
            if (NavMesh.SamplePosition(slot, out NavMeshHit hit, spacing, NavMesh.AllAreas))
            {
                return hit.position;
            }

            return boss.Position;
        }

        private bool ShouldRequestNewPath(Vector3 target)
        {
            if (_commandedTarget == null)
            {
                return true;
            }

            if (Time.time < _nextRepathAllowedAt)
            {
                return false;
            }

            // Only re-path once the player has meaningfully left the spot the bot is
            // already walking towards.
            return Vector3.Distance(_commandedTarget.Value, target) > RetargetDistance;
        }

        private void UpdateSprintState(float distance)
        {
            bool shouldSprint = distance > SprintDistance;
            if (BotOwner.Mover.Sprinting != shouldSprint)
            {
                BotOwner.Mover.Sprint(shouldSprint, false);
            }
        }
    }
}
