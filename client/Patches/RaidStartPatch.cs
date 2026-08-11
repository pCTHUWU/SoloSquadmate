using System;
using System.Reflection;
using EFT;
using HarmonyLib;

namespace soloSquadmate.Patches
{
    /// <summary>
    /// BotsController.AddActivePLayer only fires for the local human player joining a raid,
    /// making it a reliable "raid has started, player is ready" hook.
    /// </summary>
    [HarmonyPatch]
    internal static class RaidStartPatch
    {
        static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(BotsController), "AddActivePLayer");
        }

        [HarmonyPostfix]
        private static void Postfix(BotsController __instance, Player player)
        {
            try
            {
                if (player == null || __instance == null)
                {
                    return;
                }

                Plugin.Log?.LogInfo($"[SoloSquadmate] Raid started for {player.Profile?.Nickname}, side={player.Side}");
                CompanionSpawner.ResetForNewRaid();
                CompanionSpawner.TrySpawnCompanions(player, __instance);
                DynamicMapsIntegration.TryRegisterOnce();

                // Done here rather than in Awake so the other mods are guaranteed loaded. Both of
                // these are defensive shims rather than AI: they stop another installed mod
                // mistreating an ally. Neither competes with SAIN for control of the bot.
                AccessibilityIndicatorsIntegration.TryPatchOnce(Plugin.HarmonyInstance);
                RoamingBotsIntegration.TryPatchOnce(Plugin.HarmonyInstance);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError("[SoloSquadmate] RaidStartPatch failed");
                Plugin.Log?.LogError(ex);
            }
        }
    }
}
