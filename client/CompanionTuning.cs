using System;
using EFT;
using UnityEngine;

namespace soloSquadmate
{
    /// <summary>
    /// Vanilla already has looting, self-medding and squad chatter behaviour behind bot
    /// settings flags - they're just switched off for ordinary PMCs. Turning them on for
    /// companions gets real behaviour without writing a looting or medical system.
    ///
    /// Every change is made on a private copy of the bot's settings. Bot settings objects
    /// are shared between bots of the same role and difficulty, so mutating them in place
    /// would silently retune every other PMC in the raid.
    /// </summary>
    internal static class CompanionTuning
    {
        public static void Apply(BotOwner companion)
        {
            if (companion?.Settings?.FileSettings == null)
            {
                return;
            }

            try
            {
                // Isolate before touching anything - see class summary.
                BotSettings isolated = companion.Settings.Copy();
                isolated.FileSettings = isolated.FileSettings.Copy();
                companion.Settings = isolated;

                var mind = isolated.FileSettings.Mind;

                if (Plugin.CompanionLooting.Value)
                {
                    // Lets a companion work over a corpse and pick things up, which is the
                    // vanilla dead-body looting path rather than a bespoke loot system.
                    mind.CAN_TAKE_ITEMS = true;

                    // "Any item" means literally anything, so a companion will happily stuff
                    // its rig with junk and then have nowhere to put a good find. Off by
                    // default leaves vanilla's own "is this worth taking" filter in charge.
                    mind.CAN_TAKE_ANY_ITEM = Plugin.CompanionLootAnything.Value;

                    // Left off deliberately: with dropping enabled bots shed gear at random,
                    // which looks like they're throwing away the loot they just picked up.
                    mind.CAN_DROP_ITEMS = false;
                }

                if (Plugin.CompanionSelfCare.Value)
                {
                    // Ordinary bots will only reach into their secure container for meds,
                    // so they sit on a bleed with a bandage in their rig.
                    mind.CAN_USE_MEDS = true;
                    mind.MEDS_ONLY_SAFE_CONTAINER = false;
                    mind.SURGE_KIT_ONLY_SAFE_CONTAINER = false;
                    mind.CAN_USE_FOOD_DRINK = true;
                }

                if (Plugin.EnableCallouts.Value)
                {
                    mind.CAN_TALK = true;
                    mind.TALK_WITH_QUERY = true;

                    // Squad chatter is gated separately from the phrase system itself.
                    companion.BotTalk._canSay = true;
                }

                // Standing by is for bots holding a spawn area; a companion should stay
                // engaged with the player instead.
                mind.CAN_STAND_BY = false;

                if (Plugin.CapEngagementRange.Value)
                {
                    // The recall leash drags a companion back once it has already chased a
                    // target across the map. Capping aggro range stops it picking that fight
                    // in the first place, which is far less disruptive than yanking it home.
                    float range = Mathf.Max(20f, Plugin.EngagementRange.Value);
                    float previous = mind.MAX_AGGRO_BOT_DIST;

                    mind.MAX_AGGRO_BOT_DIST = range;
                    mind.MAX_AGGRO_BOT_DIST_SQR = range * range;

                    // Both the plain and squared values are read by different checks; leaving
                    // one stale makes the bot disagree with itself about what it can engage.
                    mind.MAX_AGGRO_BOT_DIST_UPPER_LIMIT = Mathf.Max(mind.MAX_AGGRO_BOT_DIST_UPPER_LIMIT, range);
                    mind.MAX_AGGRO_BOT_DIST_SQR_UPPER_LIMIT = mind.MAX_AGGRO_BOT_DIST_UPPER_LIMIT * mind.MAX_AGGRO_BOT_DIST_UPPER_LIMIT;

                    // Only worth a line when it actually changed something; the configured value
                    // matching the vanilla default is the common case and was just log noise.
                    if (!Mathf.Approximately(previous, range))
                    {
                        Plugin.Log?.LogInfo($"[SoloSquadmate:dev] Companion aggro range {previous:F0}m -> {range:F0}m.");
                    }
                }

                if (Plugin.WoundedSelfPreservation.Value)
                {
                    // Take cover when hurt rather than standing in the open trading shots.
                    mind.COVER_SELF_ALWAYS_IF_DAMAGED = true;
                }

                Plugin.Log?.LogInfo(
                    $"[SoloSquadmate:dev] Tuned companion '{companion.Profile?.Nickname}' "
                        + $"(looting={Plugin.CompanionLooting.Value}, selfCare={Plugin.CompanionSelfCare.Value}).");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Failed to apply companion tuning; bot keeps default behaviour.");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }
    }
}
