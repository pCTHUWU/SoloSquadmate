using System;
using System.Reflection;
using EFT;
using EFT.Interactive;
using EFT.UI;
using HarmonyLib;

namespace soloSquadmate.Patches
{
    /// <summary>
    /// Seals the corpse of an ally that spawned as a boss, so its signature kit cannot be looted.
    ///
    /// <para>
    /// A boss ally arrives wearing gear you cannot otherwise obtain - Killa's armour, Tagilla's
    /// hammer, the Goons' rigs - and unlike a PMC ally it did not earn that kit in a raid. Leaving
    /// the body lootable turns picking a boss role into a way to mint boss gear on demand, which
    /// is a different game from having a boss fight alongside you. Non-boss allies are unaffected:
    /// their loadouts are ordinary and recovering them is normal squad behaviour.
    /// </para>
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
    /// this, so <see cref="soloSquadmate.LootingBotsIntegration"/> covers the AI separately.
    /// </para>
    /// </summary>
    [HarmonyPatch]
    internal static class BossAllyCorpseLootPatch
    {
        private static MethodBase TargetMethod()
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
                if (!Tuning.SealBossAllyCorpses)
                {
                    return true;
                }

                if (!(lootItem is Corpse corpse)
                    || !CompanionSpawner.IsBossCompanionProfile(corpse.PlayerProfileID))
                {
                    return true;
                }

                __result = null;
                return false;
            }
            catch (Exception ex)
            {
                // This prefix runs for every lootable object the player looks at, so a throw here
                // would break interaction with the whole raid. Fall through to vanilla instead.
                Plugin.Log?.LogWarning("[SoloSquadmate] Boss-ally corpse check failed; allowing vanilla interaction.");
                Plugin.Log?.LogWarning(ex.Message);
                return true;
            }
        }
    }
}
