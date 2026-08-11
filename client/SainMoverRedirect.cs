using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using EFT;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;

namespace soloSquadmate
{
    /// <summary>
    /// Keeps allies near you without taking any decision away from SAIN.
    ///
    /// The obvious way to make an ally follow is a BigBrain layer that outranks SAIN's combat
    /// layers, which is what 0.2.0 did and why it had to be deleted: a layer that outranks SAIN
    /// *is* SAIN not driving the bot. The trick, borrowed from MiyakoCarryService, is to leave
    /// SAIN in charge of every decision and intercept only the destination it has already chosen.
    /// SAIN keeps target selection, shooting, suppression, cover evaluation and pathing; the only
    /// thing overridden is how far from you the endpoint is allowed to be.
    ///
    /// Where this deliberately differs from Miyako: they redirect *every* move command to a point
    /// beside the player whenever the ally is in a follow state, which is what makes their allies
    /// tight escorts. Here the point is only touched when it falls outside the leash, so inside it
    /// SAIN flanks, breaks contact and takes cover exactly as it wants to. Overriding a destination
    /// that was already acceptable would be fighting SAIN for no gain.
    ///
    /// Everything is resolved by name at runtime, because SAIN is a soft dependency and this
    /// project has no compile-time reference to it. A rename in a future SAIN silently means "no
    /// interception", so the failure is reported loudly at startup rather than left to be inferred
    /// from allies wandering off.
    /// </summary>
    internal static class SainMoverRedirect
    {
        private const string MoverTypeName = "SAIN.SAINComponent.Classes.Mover.SAINMoverClass";

        private static bool _attempted;
        private static PropertyInfo? _botProperty;
        private static PropertyInfo? _botOwnerProperty;

        /// <summary>True once the destination interception is actually live.</summary>
        public static bool Active { get; private set; }

        public static void TryPatchOnce(Harmony harmony)
        {
            if (_attempted)
            {
                return;
            }

            _attempted = true;

            if (!Plugin.KeepAlliesNear.Value)
            {
                Plugin.Log?.LogInfo(
                    "[SoloSquadmate] 'Keep Allies Near You' is off; SAIN decides where allies go with no leash.");
                return;
            }

            try
            {
                Type? moverType = FindSainType(MoverTypeName);
                if (moverType == null)
                {
                    Plugin.Log?.LogWarning(
                        "[SoloSquadmate] SAIN not found, so allies cannot be kept near you - that leash works by "
                            + "intercepting SAIN's own movement. Allies will still spawn and fight on vanilla AI.");
                    return;
                }

                // SAIN.SAINComponent.BotBase, which the mover inherits from, exposes BotOwner
                // directly as a shortcut over Bot.BotOwner - so one hop normally does it. The two
                // hop path is kept as a fallback in case that shortcut is ever dropped, since
                // losing it would otherwise disable the leash for a purely cosmetic upstream edit.
                // Inherited *public instance* members need no FlattenHierarchy; that flag only
                // affects statics, and is left off so its absence is not mistaken for a bug.
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
                _botOwnerProperty = moverType.GetProperty("BotOwner", flags);

                if (_botOwnerProperty == null)
                {
                    _botProperty = moverType.GetProperty("Bot", flags);
                    _botOwnerProperty = _botProperty?.PropertyType.GetProperty("BotOwner", flags);
                }

                if (_botOwnerProperty == null)
                {
                    Plugin.Log?.LogError(
                        "[SoloSquadmate] SAIN's mover exposes neither BotOwner nor Bot.BotOwner, so allies cannot be "
                            + "kept near you. This is a SAIN version mismatch - allies will wander. Nothing else is "
                            + "affected.");
                    return;
                }

                MethodInfo? runTo = AccessTools.Method(moverType, "RunToPoint");
                MethodInfo? walkTo = AccessTools.Method(moverType, "WalkToPoint");

                if (runTo == null || walkTo == null)
                {
                    Plugin.Log?.LogError(
                        "[SoloSquadmate] SAIN's mover no longer has RunToPoint/WalkToPoint, so allies cannot be kept "
                            + "near you. This is a SAIN version mismatch - allies will wander.");
                    return;
                }

                var prefix = new HarmonyMethod(typeof(SainMoverRedirect), nameof(ClampDestination));
                harmony.Patch(runTo, prefix: prefix);
                harmony.Patch(walkTo, prefix: prefix);

                Active = true;
                Plugin.Log?.LogInfo(
                    $"[SoloSquadmate] Allies leashed to {Plugin.MaxDistanceFromYou.Value:F0}m by redirecting SAIN's "
                        + "own destinations. SAIN still decides everything else.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError("[SoloSquadmate] Failed to hook SAIN's mover; allies will wander.");
                Plugin.Log?.LogError(ex.ToString());
            }
        }

        /// <summary>
        /// Prefix on both RunToPoint and WalkToPoint. Harmony binds <c>point</c> by parameter name,
        /// and it is the first parameter of both, so one prefix serves both signatures despite them
        /// differing further along (RunToPoint carries an ESprintUrgency).
        ///
        /// Returns void: this never cancels SAIN's move, it only edits where the move ends.
        /// </summary>
        private static void ClampDestination(object __instance, ref Vector3 point)
        {
            try
            {
                // Ordered cheapest-first on purpose. This is a prefix on SAIN's mover, so it runs
                // for *every* SAIN-driven bot in the raid - dozens on a big map - not just ours.
                // Everything above the reflection call is a field read or a count.
                if (!Plugin.KeepAlliesNear.Value)
                {
                    return;
                }

                if (CompanionSpawner.Companions.Count == 0)
                {
                    return;
                }

                Player? boss = CompanionSpawner.Boss;
                if (boss == null)
                {
                    return;
                }

                BotOwner? bot = ResolveBotOwner(__instance);
                if (bot == null || !CompanionSpawner.IsCompanionProfile(bot.ProfileId))
                {
                    return;
                }

                float leash = Mathf.Max(1f, Plugin.MaxDistanceFromYou.Value);
                Vector3 bossPosition = boss.Position;
                Vector3 fromBoss = point - bossPosition;

                // Inside the leash SAIN gets its destination untouched. This is the whole point:
                // flanking, breaking contact and repositioning to cover all end somewhere within
                // the band, and rewriting those would be overriding SAIN for nothing.
                if (fromBoss.sqrMagnitude <= leash * leash)
                {
                    return;
                }

                // Outside it, pull the endpoint back along the same bearing rather than snapping to
                // the player. The direction SAIN chose still carries its intent - it wanted to go
                // that way - so the nearest in-band point on that line is the smallest correction
                // that honours the leash.
                Vector3 clamped = bossPosition + fromBoss.normalized * leash;

                // An unreachable clamp would be worse than no clamp: the bot would path to nothing
                // and stall. If the navmesh has nothing there, leave SAIN's original point alone.
                if (NavMesh.SamplePosition(clamped, out NavMeshHit hit, 5f, NavMesh.AllAreas))
                {
                    point = hit.position;
                }
            }
            catch
            {
                // Never let a leash calculation break SAIN's movement. Leaving point untouched
                // means the ally simply moves where SAIN wanted.
            }
        }

        /// <summary>
        /// Mover to BotOwner, resolved once per bot instead of once per move command.
        ///
        /// A reflective <c>GetValue</c> on every call is the wrong cost for a prefix that fires for
        /// every SAIN-driven bot on the map, and the mapping never changes for a given mover - one
        /// mover belongs to one bot for its whole life.
        ///
        /// A ConditionalWeakTable rather than a Dictionary so a despawned bot's mover is collected
        /// normally. A plain dictionary would hold both alive until something cleared it, which is
        /// a leak that only shows up on long raids - and clearing it per raid would still pin every
        /// bot that died during one.
        /// </summary>
        private static readonly ConditionalWeakTable<object, BotOwner> _botOwnerByMover =
            new ConditionalWeakTable<object, BotOwner>();

        private static BotOwner? ResolveBotOwner(object mover)
        {
            if (mover == null || _botOwnerProperty == null)
            {
                return null;
            }

            if (_botOwnerByMover.TryGetValue(mover, out BotOwner cached))
            {
                // Cached entries can still go stale the Unity way: the bot may have been destroyed
                // since. == null is the lifetime-aware check; ?. would not be.
                return cached == null ? null : cached;
            }

            // _botProperty is only set when the direct BotOwner shortcut was missing, so its
            // presence is what selects between the one hop and two hop paths.
            object? target = _botProperty == null ? mover : _botProperty.GetValue(mover);
            BotOwner? resolved = target == null ? null : _botOwnerProperty.GetValue(target) as BotOwner;

            // Only cache a real result. Caching null would pin a failed lookup forever, and the
            // failure is usually "SAIN has not finished wiring this bot up yet".
            if (resolved != null)
            {
                _botOwnerByMover.Add(mover, resolved);
            }

            return resolved;
        }

        /// <summary>
        /// Plain reflection rather than <c>AccessTools.TypeByName</c>, which logs a HarmonyX warning
        /// on every miss - and a miss is the normal case when SAIN is not installed.
        /// </summary>
        private static Type? FindSainType(string fullName)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Type? type = assembly.GetType(fullName, throwOnError: false);
                    if (type != null)
                    {
                        return type;
                    }
                }
                catch
                {
                    // A dynamic assembly that refuses GetType() must not break detection.
                }
            }

            return null;
        }
    }
}
