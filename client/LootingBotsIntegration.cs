using System;
using System.Reflection;
using EFT.Interactive;
using HarmonyLib;

namespace soloSquadmate
{
    /// <summary>
    /// Stops Looting Bots' AI stripping the corpse of an ally that spawned as a boss.
    ///
    /// <para>
    /// Without this the seal is worth very little. Looting Bots is installed here and its bots
    /// sweep corpses aggressively, so a boss ally's kit would simply be carried off by whichever
    /// scav reached the body first - the gear would still leave the raid, just not with you.
    /// </para>
    ///
    /// <para>
    /// Looting Bots finds corpses by sweeping colliders, not through the player's interaction
    /// helper, so <see cref="Patches.BossAllyCorpseLootPatch"/> does not cover it. The hook here
    /// is <c>LootingBrain.SetLoot</c>: the single point where a bot commits to a loot target,
    /// whatever path found it. Refusing there leaves the bot free to pick a different target on
    /// its next scan rather than stranding it on one it will never reach.
    /// </para>
    ///
    /// <para>
    /// Bound reflectively, like <see cref="AccessibilityIndicatorsIntegration"/>: Looting Bots is
    /// optional, and SoloSquadmate must not carry a hard reference to it.
    /// </para>
    /// </summary>
    internal static class LootingBotsIntegration
    {
        private const string LootingBrainType = "LootingBots.Components.LootingBrain";

        private static bool _attempted;

        public static void TryPatchOnce(Harmony harmony)
        {
            if (_attempted)
            {
                return;
            }

            _attempted = true;

            if (!Tuning.SealBossAllyCorpses)
            {
                return;
            }

            try
            {
                Type? type = AccessTools.TypeByName(LootingBrainType);
                MethodInfo? target = type == null ? null : AccessTools.Method(type, "SetLoot");
                if (target == null)
                {
                    Plugin.Log?.LogInfo(
                        "[SoloSquadmate] Looting Bots not present; boss-ally corpses are sealed against you only.");
                    return;
                }

                harmony.Patch(
                    target,
                    prefix: new HarmonyMethod(typeof(LootingBotsIntegration), nameof(SkipBossAllyCorpses)));

                Plugin.Log?.LogInfo("[SoloSquadmate] Looting Bots hooked; boss-ally corpses are sealed against AI too.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate] Could not hook Looting Bots corpse selection (non-fatal).");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }

        /// <summary>
        /// Returning false makes the bot drop this candidate without setting it as active loot.
        /// Named __0 because the parameter is matched positionally against a type this assembly
        /// does not reference.
        /// </summary>
        private static bool SkipBossAllyCorpses(InteractableObject __0)
        {
            try
            {
                return __0 is not Corpse corpse
                    || !CompanionSpawner.IsBossCompanionProfile(corpse.PlayerProfileID);
            }
            catch
            {
                // Never let this break the other mod's looting loop.
                return true;
            }
        }
    }
}
