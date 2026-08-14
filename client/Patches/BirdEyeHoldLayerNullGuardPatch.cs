using System;
using System.Reflection;
using Comfort.Common;
using EFT;
using HarmonyLib;

namespace soloSquadmate.Patches
{
    /// <summary>
    /// Null-guards vanilla <c>BirdEyeHoldLayer.OnGoalEnemyChanged</c>, which throws whenever the
    /// goal enemy it is tracking has just died.
    ///
    /// <para>
    /// The layer keeps a subscription to its target's <c>OnInventoryOpened</c> event, and this
    /// method moves that subscription when the target changes. To do so it resolves the enemy with
    /// <c>GameWorld.GetAlivePlayerByProfileID</c> - but the usual reason the goal enemy changes is
    /// that the enemy was killed, so the lookup returns null and the very next instruction
    /// dereferences it (IL_0022 for the unsubscribe, IL_006B for the subscribe).
    /// </para>
    ///
    /// <para>
    /// This is not cosmetic, which is why it is worth patching. The event chain runs inside the
    /// kill path - <c>ApplyShot -> ApplyDamage -> DestroyBodyPart -> Kill -> DeleteInfoAboutEnemy
    /// -> set_GoalEnemy -> here</c> - so throwing from this subscriber abandons the rest of that
    /// chain until Unity catches it at the outer boundary. Across 13 raids on 2026-08-13 it was 13
    /// of the 29 exceptions in the client log, the single largest source.
    /// </para>
    ///
    /// <para>
    /// <b>The method is replaced rather than skipped, and the difference matters.</b> Its middle
    /// step - <c>_lastEnemy = _owner.Memory.GoalEnemy</c> - is bookkeeping, not an optimisation. A
    /// prefix that simply returned false on the failing case would leave <c>_lastEnemy</c> holding
    /// the dead enemy forever, so every subsequent change would hit the same null and the fix would
    /// make things worse rather than better. What follows is the original three steps with the two
    /// missing null checks, and the bookkeeping runs even if either subscription step fails.
    /// </para>
    ///
    /// <para>
    /// Deliberately not restricted to our own allies. This is a null check on a vanilla bug, not an
    /// AI decision being taken away from a bot, so there is nothing to be gained by letting the
    /// real Goons keep throwing - and the exception damages EFT's kill path regardless of whose
    /// BirdEye it is. You only meet it because SAIN's Goons handling strips BirdEye's *fight*
    /// layer but leaves this *hold* layer running on an ally that has no Goons squad.
    /// </para>
    /// </summary>
    [HarmonyPatch]
    internal static class BirdEyeHoldLayerNullGuardPatch
    {
        private static bool _failureLogged;

        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(BirdEyeHoldLayer), nameof(BirdEyeHoldLayer.OnGoalEnemyChanged));
        }

        /// <param name="____lastEnemy">
        /// <c>BirdEyeHoldLayer._lastEnemy</c>. Four underscores: Harmony strips exactly three, and
        /// the field itself starts with one.
        /// </param>
        /// <param name="____owner">
        /// <c>BaseLogicLayerSimple._owner</c>, inherited five levels up the layer's base chain.
        /// </param>
        [HarmonyPrefix]
        private static bool Prefix(BirdEyeHoldLayer __instance, ref EnemyInfo ____lastEnemy, BotOwner ____owner)
        {
            // Rebuilt each time rather than cached, because delegate equality is by target and
            // method - so this compares equal to the one vanilla created, and -= still matches it.
            var handler = new Action<Player, bool>(__instance.OnTargetInventoryOpened);

            // Step 1: drop the subscription on the previous target, if it is still resolvable.
            try
            {
                Player previous = ResolvePlayer(____lastEnemy);
                if (previous != null)
                {
                    previous.OnInventoryOpened -= handler;
                }
            }
            catch (Exception ex)
            {
                LogFailureOnce(ex);
            }

            // Step 2: the bookkeeping. Outside the try blocks on purpose - if this is ever skipped,
            // _lastEnemy keeps pointing at a corpse and every later call repeats the same failure.
            ____lastEnemy = ____owner == null ? null : ____owner.Memory?.GoalEnemy;

            // Step 3: subscribe to the new target, if there is one and it is alive.
            try
            {
                Player next = ResolvePlayer(____lastEnemy);
                if (next != null)
                {
                    next.OnInventoryOpened += handler;
                }
            }
            catch (Exception ex)
            {
                LogFailureOnce(ex);
            }

            return false;
        }

        /// <summary>
        /// The live <see cref="Player"/> behind an <see cref="EnemyInfo"/>, or null if it is gone.
        /// Null is the ordinary case here, not an error: a killed enemy stops being an alive player.
        /// </summary>
        private static Player? ResolvePlayer(EnemyInfo? enemy)
        {
            string? profileId = enemy?.Person?.ProfileId;
            if (string.IsNullOrEmpty(profileId))
            {
                return null;
            }

            GameWorld gameWorld = Singleton<GameWorld>.Instance;

            // == null rather than ?., because GameWorld is a UnityEngine.Object and a destroyed one
            // is not real-null. Same for the Player that comes back.
            if (gameWorld == null)
            {
                return null;
            }

            Player found = gameWorld.GetAlivePlayerByProfileID(profileId!);
            return found == null ? null : found;
        }

        private static void LogFailureOnce(Exception ex)
        {
            if (_failureLogged)
            {
                return;
            }

            _failureLogged = true;
            Plugin.Log?.LogWarning(
                "[SoloSquadmate] BirdEye hold-layer guard hit an unexpected failure; the layer's "
                    + "inventory-watch subscription may be out of step. Harmless, and reported once: "
                    + ex.Message);
        }
    }
}
