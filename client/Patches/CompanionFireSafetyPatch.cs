using System;
using System.Reflection;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace soloSquadmate.Patches
{
    /// <summary>
    /// Vanilla bots don't account for a friendly standing in their firing lane, which for a
    /// companion following you around means shooting you in the back. This blocks a
    /// companion's shot while the player (or another companion) is between it and its
    /// target.
    /// </summary>
    [HarmonyPatch]
    internal static class CompanionFireSafetyPatch
    {
        static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(ShootData), nameof(ShootData.Shoot));
        }

        // SAIN's rate-of-fire patch (BotShootPatch) is a cancelling prefix on this same method,
        // and it does not hand control back: once SAIN is active for a bot it fires the shot
        // itself and returns false on *every* path. Running after it therefore meant this never
        // executed for any companion, because SAIN drives all of them. High runs first: a blocked
        // lane cancels the shot before SAIN sees it, and a clear lane returns true so SAIN's fire
        // control still decides the rate. The only calls pre-empted are ones we want stopped.
        [HarmonyPrefix]
        [HarmonyPriority(Priority.High)]
        private static bool Prefix(ShootData __instance, ref bool __result)
        {
            try
            {
                if (!Tuning.FriendlyFireSafety)
                {
                    return true;
                }

                BotOwner bot = __instance._owner;
                if (bot == null || !FriendlyLane.IsCompanion(bot))
                {
                    return true;
                }

                Vector3? muzzle = bot.WeaponRoot?.position;
                Vector3? targetPos = bot.Memory?.GoalEnemy?.Person?.Position;
                if (muzzle == null || targetPos == null)
                {
                    return true;
                }

                if (!FriendlyLane.IsBlocked(bot, muzzle.Value, targetPos.Value))
                {
                    return true;
                }

                // Report "did not shoot" so the bot's own logic keeps looking for a shot
                // rather than believing it already fired.
                __result = false;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate] Fire safety check failed; allowing the shot.");
                Plugin.Log?.LogWarning(ex.Message);
                return true;
            }
        }

    }
}
