using System;
using System.Reflection;
using EFT;
using EFT.Interactive;
using EFT.UI;
using HarmonyLib;

namespace soloSquadmate.Patches
{
    /// <summary>
    /// Seals companion corpses against the player when the Allies Lootable setting is off.
    ///
    /// <para>
    /// The game already has an idiom for "this corpse offers no interactions": its own
    /// <c>GetAvailableActions(GamePlayerOwner, LootItem)</c> opens with
    /// <c>if (lootItem is Corpse { IsZombieCorpse: not false }) return null;</c>. Returning null is
    /// therefore a result the calling code is written to handle, which is why this copies it
    /// rather than trying to strip individual actions out of the returned list.
    /// </para>
    ///
    /// <para>
    /// This is the player half only. Looting Bots finds corpses by collider sweep and never calls
    /// this, so <see cref="LootingBotsIntegration"/> covers the AI separately.
    /// </para>
    /// </summary>
    [HarmonyPatch]
    internal static class CompanionCorpseLootPatch
    {
        static MethodBase TargetMethod()
        {
            // Overloaded per interactable type; corpses take the LootItem overload, since
            // Corpse derives from LootItem.
            return AccessTools.Method(
                typeof(InteractionContextHelper),
                nameof(InteractionContextHelper.GetAvailableActions),
                new[] { typeof(GamePlayerOwner), typeof(LootItem) });
        }

        [HarmonyPrefix]
        private static bool Prefix(LootItem lootItem, ref AvailableInteractionState __result)
        {
            try
            {
                if (Plugin.AlliesLootable.Value)
                {
                    return true;
                }

                if (!(lootItem is Corpse corpse)
                    || !CompanionSpawner.IsCompanionProfile(corpse.PlayerProfileID))
                {
                    return true;
                }

                __result = null;
                return false;
            }
            catch (Exception ex)
            {
                // A throw here would break interaction with every lootable object in the raid,
                // so fall through to vanilla rather than risk it.
                Plugin.Log?.LogWarning("[SoloSquadmate] Corpse loot check failed; allowing vanilla interaction.");
                Plugin.Log?.LogWarning(ex.Message);
                return true;
            }
        }
    }
}
