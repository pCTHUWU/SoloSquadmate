using System;
using System.Reflection;
using EFT.Interactive;
using HarmonyLib;

namespace soloSquadmate
{
    /// <summary>
    /// Stops Looting Bots' AI stripping dead companions when <see cref="Plugin.AlliesLootable"/>
    /// is off.
    ///
    /// <para>
    /// Looting Bots finds corpses by sweeping colliders, not through the player's interaction
    /// helper, so <see cref="CompanionCorpseLootPatch"/> does not cover it. The hook here is
    /// <c>LootingBrain.SetLoot</c>: the single point where a bot commits to a loot target,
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

            // Patch unconditionally rather than gating on the setting here: the config is
            // reloadable at runtime, and the prefix is a no-op while allies are lootable.
            try
            {
                Type? type = AccessTools.TypeByName(LootingBrainType);
                MethodInfo? target = type == null ? null : AccessTools.Method(type, "SetLoot");
                if (target == null)
                {
                    Plugin.Log?.LogInfo("[SoloSquadmate] Looting Bots not present; ally corpses are only protected from you.");
                    return;
                }

                harmony.Patch(
                    target,
                    prefix: new HarmonyMethod(typeof(LootingBotsIntegration), nameof(SkipCompanionCorpses)));

                Plugin.Log?.LogInfo("[SoloSquadmate] Looting Bots hooked; ally corpses respect the lootable setting.");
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
        private static bool SkipCompanionCorpses(InteractableObject __0)
        {
            try
            {
                if (Plugin.AlliesLootable.Value)
                {
                    return true;
                }

                return __0 is not Corpse corpse
                    || !CompanionSpawner.IsCompanionProfile(corpse.PlayerProfileID);
            }
            catch
            {
                // Never let this break the other mod's looting loop.
                return true;
            }
        }
    }
}
