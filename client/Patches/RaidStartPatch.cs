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

                // Done here rather than in Awake so the other mods are guaranteed loaded. The first
                // two are defensive shims rather than AI: they stop another installed mod
                // mistreating an ally. Neither competes with SAIN for control of the bot.
                AccessibilityIndicatorsIntegration.TryPatchOnce(Plugin.HarmonyInstance);
                RoamingBotsIntegration.TryPatchOnce(Plugin.HarmonyInstance);

                // Keeps AI looters off a boss ally's sealed corpse. Same shim category: it stops
                // another mod undoing something this one did, and touches no AI decision.
                LootingBotsIntegration.TryPatchOnce(Plugin.HarmonyInstance);

                // The leash. Also not a competing AI - it edits the endpoint of a move SAIN has
                // already decided on, and only when that endpoint falls outside the leash.
                SainMoverRedirect.TryPatchOnce(Plugin.HarmonyInstance);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError("[SoloSquadmate] RaidStartPatch failed");
                Plugin.Log?.LogError(ex);
            }
        }
    }
}
