using System;
using System.Linq;
using System.Reflection;
using EFT;
using HarmonyLib;

namespace soloSquadmate.Patches
{
    /// <summary>
    /// Some server-side balance mods (e.g. SVM's HostileSamePMC option) or other bot-AI
    /// mods can make same-side PMC bots hostile toward each other, which could otherwise
    /// re-add the player as an enemy on the companion's BotsGroup after the one-time
    /// DeleteInfoAboutEnemy call at spawn. This blocks only that one specific
    /// companion-vs-boss relationship; every other bot's hostility is untouched.
    /// </summary>
    [HarmonyPatch]
    internal static class CompanionEnemyGuardPatch
    {
        static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.AddEnemy));
        }

        // SAIN patches BotsGroup.AddEnemy too, also with a cancelling prefix, and at equal priority
        // the winner would be registration order. Low runs after SAIN's: if SAIN cancels the call
        // this never runs (nothing is added, which is the outcome we wanted anyway), and if SAIN
        // lets it through we still block the one companion-vs-boss relationship we care about.
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Low)]
        private static bool Prefix(BotsGroup __instance, IPlayer person, ref bool __result)
        {
            try
            {
                var boss = CompanionSpawner.Boss;
                if (boss == null || person == null || CompanionSpawner.Companions.Count == 0)
                {
                    return true;
                }

                if (person.ProfileId != boss.ProfileId)
                {
                    return true;
                }

                if (!__instance._members.Any(m => CompanionSpawner.Companions.Contains(m)))
                {
                    return true;
                }

                __result = false;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate] CompanionEnemyGuardPatch failed, allowing default behavior.");
                Plugin.Log?.LogWarning(ex.Message);
                return true;
            }
        }
    }
}
