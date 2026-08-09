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

        [HarmonyPrefix]
        private static bool Prefix(ShootData __instance, ref bool __result)
        {
            try
            {
                if (!Plugin.FriendlyFireSafety.Value)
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
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Fire safety check failed; allowing the shot.");
                Plugin.Log?.LogWarning(ex.Message);
                return true;
            }
        }

    }
}
