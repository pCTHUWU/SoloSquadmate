using System;
using System.Reflection;
using EFT;
using HarmonyLib;

namespace soloSquadmate
{
    /// <summary>
    /// SRB (Salco's Roaming Bots) registers a BigBrain roaming layer for PMC brains, which
    /// covers the same bots our companions are. Our follow layer sits at a higher priority
    /// so it wins while actively catching up, but once a companion is close enough that
    /// following goes idle, SRB's layer is free to take over and wander it off.
    ///
    /// Rather than force the user to disable PMC roaming globally (which would remove the
    /// point of the mod for every other PMC), this marks only our companions as ineligible
    /// to roam.
    /// </summary>
    internal static class RoamingBotsIntegration
    {
        private const string EligibilityType = "SalcosRoamingBots.Utilities.BotEligibility";

        private static bool _attempted;

        public static void TryPatchOnce(Harmony harmony)
        {
            if (_attempted)
            {
                return;
            }

            _attempted = true;

            if (!Plugin.ExcludeCompanionsFromRoaming.Value)
            {
                return;
            }

            try
            {
                Type? type = AccessTools.TypeByName(EligibilityType);
                MethodInfo? target = type == null ? null : AccessTools.Method(type, "CanRoam");
                if (target == null)
                {
                    return;
                }

                harmony.Patch(
                    target,
                    prefix: new HarmonyMethod(typeof(RoamingBotsIntegration), nameof(BlockCompanionRoaming)));

                Plugin.Log?.LogInfo("[SoloSquadmate:dev] Salco's Roaming Bots detected; companions excluded from roaming so they keep following you.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Could not exclude companions from Salco's Roaming Bots (non-fatal).");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }

        /// <summary>
        /// Returning false skips SRB's own eligibility check and reports "cannot roam".
        /// </summary>
        private static bool BlockCompanionRoaming(BotOwner bot, ref bool __result)
        {
            try
            {
                if (bot == null)
                {
                    return true;
                }

                foreach (BotOwner companion in CompanionSpawner.Companions)
                {
                    if (companion != null && ReferenceEquals(companion, bot))
                    {
                        __result = false;
                        return false;
                    }
                }
            }
            catch
            {
                // Never let this break the other mod's bot handling.
            }

            return true;
        }
    }
}
