using System;
using System.Reflection;
using EFT;
using HarmonyLib;

namespace soloSquadmate
{
    /// <summary>
    /// Accessibility Indicators' own "Show Teammates" toggle only suppresses indicators for
    /// non-AI (Fika) squadmates, so AI companions keep generating footstep/gear indicators
    /// even once they share your group id and render in the friendly colour. This skips
    /// those indicator patches for our companions specifically.
    ///
    /// Shot and voice-line indicators are deliberately left alone: those patches don't
    /// receive a Player, and hearing a companion open fire is usually wanted.
    /// </summary>
    internal static class AccessibilityIndicatorsIntegration
    {
        private static readonly string[] IndicatorPatchTypes =
        {
            "AccessibilityIndicators.Patches.PlayStepSoundPatch",
            "AccessibilityIndicators.Patches.PlayGearSoundPatch",
            "AccessibilityIndicators.Patches.DefaultPlayPatch",
        };

        private static bool _attempted;

        public static void TryPatchOnce(Harmony harmony)
        {
            if (_attempted)
            {
                return;
            }

            _attempted = true;

            if (!Plugin.HideCompanionIndicators.Value)
            {
                return;
            }

            int patched = 0;
            foreach (string typeName in IndicatorPatchTypes)
            {
                try
                {
                    Type? type = AccessTools.TypeByName(typeName);
                    MethodInfo? target = type == null ? null : AccessTools.Method(type, "PatchPostfix");
                    if (target == null)
                    {
                        continue;
                    }

                    harmony.Patch(
                        target,
                        prefix: new HarmonyMethod(typeof(AccessibilityIndicatorsIntegration), nameof(SkipIndicatorForCompanions)));
                    patched++;
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"[SoloSquadmate:dev] Could not suppress indicators via {typeName} (non-fatal).");
                    Plugin.Log?.LogWarning(ex.Message);
                }
            }

            if (patched > 0)
            {
                Plugin.Log?.LogInfo($"[SoloSquadmate:dev] Suppressing Accessibility Indicators output for companions ({patched} hook(s)).");
            }
        }

        /// <summary>
        /// Returning false skips the indicator postfix entirely for that sound.
        /// </summary>
        private static bool SkipIndicatorForCompanions(Player __0)
        {
            try
            {
                if (__0 == null)
                {
                    return true;
                }

                foreach (BotOwner companion in CompanionSpawner.Companions)
                {
                    if (companion != null && ReferenceEquals(companion.GetPlayer, __0))
                    {
                        return false;
                    }
                }
            }
            catch
            {
                // Never let this break the other mod's audio handling.
            }

            return true;
        }
    }
}
