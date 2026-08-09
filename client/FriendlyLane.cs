using EFT;
using UnityEngine;

namespace soloSquadmate
{
    /// <summary>
    /// Shared "is a friendly standing in this firing lane" test. Extracted from
    /// CompanionFireSafetyPatch so suppression uses the identical geometry: suppression aims at a
    /// remembered position rather than a visible enemy, so it needs the same check run against a
    /// different endpoint, and two copies of this maths would inevitably drift apart.
    /// </summary>
    internal static class FriendlyLane
    {
        /// <summary>
        /// Radius of the safety cylinder traced along the shot. Roughly a body width, so
        /// grazing lanes still allow the shot.
        /// </summary>
        public const float LaneRadius = 0.6f;

        /// <summary>Only consider blockers actually between shooter and target.</summary>
        public const float MinBlockerDistance = 0.5f;

        /// <summary>
        /// True if the player or another companion sits inside the cylinder swept from
        /// <paramref name="muzzle"/> to <paramref name="target"/>.
        /// </summary>
        public static bool IsBlocked(BotOwner shooter, Vector3 muzzle, Vector3 target)
        {
            Vector3 toTarget = target - muzzle;
            float shotDistance = toTarget.magnitude;
            if (shotDistance <= MinBlockerDistance)
            {
                return false;
            }

            Vector3 direction = toTarget / shotDistance;

            Player? boss = CompanionSpawner.Boss;
            if (boss != null && boss.HealthController?.IsAlive == true &&
                IsInsideLane(boss.Position, muzzle, direction, shotDistance))
            {
                return true;
            }

            foreach (BotOwner companion in CompanionSpawner.Companions)
            {
                if (companion == null || companion.IsDead || ReferenceEquals(companion, shooter))
                {
                    continue;
                }

                if (IsInsideLane(companion.Position, muzzle, direction, shotDistance))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Treats the friendly as a vertical capsule and checks whether it intersects the
        /// cylinder swept from muzzle to target.
        /// </summary>
        private static bool IsInsideLane(Vector3 friendlyFeet, Vector3 muzzle, Vector3 direction, float shotDistance)
        {
            // Position reports feet; aim at centre mass so a crouched ally still counts.
            Vector3 friendly = friendlyFeet + Vector3.up * 0.9f;

            Vector3 toFriendly = friendly - muzzle;
            float along = Vector3.Dot(toFriendly, direction);

            // Behind the muzzle, or further away than the intended target.
            if (along < MinBlockerDistance || along > shotDistance)
            {
                return false;
            }

            Vector3 closestPointOnLane = muzzle + direction * along;
            return Vector3.Distance(friendly, closestPointOnLane) <= LaneRadius;
        }

        public static bool IsCompanion(BotOwner bot)
        {
            foreach (BotOwner companion in CompanionSpawner.Companions)
            {
                if (ReferenceEquals(companion, bot))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
