using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using UnityEngine;

namespace soloSquadmate
{
    /// <summary>
    /// Reports whether SAIN actually attached to each ally.
    ///
    /// This matters more than it looks. The whole design now delegates ally behaviour to SAIN, so
    /// an ally SAIN declines to take is not "slightly worse" - it silently reverts to vanilla brain
    /// AI, and nothing else in this mod would notice. SAIN does decline in real raids: its
    /// <c>IsAssignedBrainAllowed</c> destroys its component for a bot whose brain is not in the
    /// list its preset covers, which has been observed live on PlayerScav-side bots
    /// ("Bot19 is a PlayerScav but does not have any of these BaseBrains ... Destroying SAIN").
    /// If that happens to a role you picked, this is the line that tells you.
    ///
    /// Polled rather than checked once, because SAIN attaches from its own spawn controller and
    /// allies are spawned sequentially - the last of four is still being wired up long after the
    /// first is done. A single check fired too early and cried wolf; see <see cref="GiveUpSeconds"/>.
    /// </summary>
    internal static class SainAllyCheck
    {
        /// <summary>How soon after spawn the first check runs.</summary>
        private const float FirstCheckSeconds = 5f;

        /// <summary>Gap between retries once the first check comes up empty.</summary>
        private const float RetrySeconds = 2f;

        /// <summary>
        /// How long to keep retrying before calling it a real failure.
        ///
        /// A single check was wrong. Allies spawn sequentially and the last of three or four is
        /// still being wired up well past five seconds, so a one-shot check reported "SAIN did NOT
        /// attach" for the last ally in three consecutive raids - while SAIN's own log contained no
        /// "Destroying SAIN" line for any of them. It had not refused them; the check was early.
        /// A false alarm here is worse than no alarm, because the message tells you to go and
        /// change a role that was never the problem.
        /// </summary>
        private const float GiveUpSeconds = 30f;

        private sealed class PendingCheck
        {
            public PendingCheck(BotOwner bot, float now)
            {
                Bot = bot;
                NextCheckAt = now + FirstCheckSeconds;
                DeadlineAt = now + GiveUpSeconds;
            }

            public BotOwner Bot { get; }

            public float NextCheckAt { get; set; }

            public float DeadlineAt { get; }
        }

        private static readonly List<PendingCheck> _pending = new List<PendingCheck>();
        private static Type? _botComponentType;
        private static bool _sainLookedUp;

        public static void Reset()
        {
            _pending.Clear();
        }

        public static void Queue(BotOwner bot)
        {
            if (bot != null)
            {
                _pending.Add(new PendingCheck(bot, Time.time));
            }
        }

        public static void Tick()
        {
            if (_pending.Count == 0)
            {
                return;
            }

            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                PendingCheck pending = _pending[i];
                if (Time.time < pending.NextCheckAt)
                {
                    continue;
                }

                bool settled;
                try
                {
                    settled = Poll(pending);
                }
                catch (Exception ex)
                {
                    // A diagnostic must never be the thing that breaks a raid. Drop this ally's
                    // check rather than retrying a throw every two seconds for the whole raid.
                    Plugin.Log?.LogWarning($"[SoloSquadmate] SAIN ally check failed (non-fatal): {ex.Message}");
                    settled = true;
                }

                if (settled)
                {
                    _pending.RemoveAt(i);
                }
                else
                {
                    pending.NextCheckAt = Time.time + RetrySeconds;
                }
            }
        }

        /// <summary>
        /// Returns true when this ally is settled and needs no more polling - either SAIN was
        /// found, the bot is gone, or the deadline passed and the outcome has been reported.
        /// </summary>
        private static bool Poll(PendingCheck pending)
        {
            BotOwner bot = pending.Bot;

            // == null, not ?., because a destroyed bot is not real-null. See the raid-end crash.
            if (bot == null || bot.IsDead)
            {
                return true;
            }

            Type? componentType = ResolveBotComponentType();
            string name = bot.Profile?.Nickname ?? "ally";

            if (componentType == null)
            {
                Plugin.Log?.LogWarning(
                    $"[SoloSquadmate] SAIN is not installed, so '{name}' is running on vanilla brain AI. "
                        + "This mod delegates all ally behaviour to SAIN; without it an ally will not act like one.");
                return true;
            }

            if (HasComponent(bot, componentType))
            {
                Plugin.Log?.LogInfo($"[SoloSquadmate] SAIN is driving '{name}'.");
                return true;
            }

            if (Time.time < pending.DeadlineAt)
            {
                return false;
            }

            // Out of time. Distinguish the two failures rather than blaming the role for both: an
            // unassigned brain means the bot never finished initialising, which is not SAIN
            // refusing it and not something a different role would fix.
            string brain = bot.Brain?.BaseBrain?.ShortName() ?? string.Empty;

            if (string.IsNullOrEmpty(brain))
            {
                Plugin.Log?.LogWarning(
                    $"[SoloSquadmate] Could not verify SAIN on '{name}' after {GiveUpSeconds:F0}s - it still has no "
                        + "brain assigned, so it never finished initialising. SAIN has not refused it; changing the "
                        + "role will not help.");
                return true;
            }

            Plugin.Log?.LogWarning(
                $"[SoloSquadmate] SAIN did NOT attach to '{name}' (brain '{brain}'). It is running on vanilla brain "
                    + "AI, not SAIN. Check SAIN's log for 'Destroying SAIN for this bot' - its preset may not cover "
                    + "this brain. Pick a different role.");
            return true;
        }

        private static bool HasComponent(BotOwner bot, Type componentType)
        {
            // SAIN has attached its component to the BotOwner's own object in every version seen
            // here, but the player object is checked too so a move between the two does not read
            // as "SAIN is missing" and send someone chasing a phantom.
            Component? found = bot.gameObject != null ? bot.gameObject.GetComponent(componentType) : null;
            if (found != null)
            {
                return true;
            }

            // == null rather than ?.: ?. tests real null and would step into a destroyed Player,
            // and .gameObject is native.
            Player player = bot.GetPlayer;
            if (player == null)
            {
                return false;
            }

            GameObject? playerObject = player.gameObject;
            return playerObject != null && playerObject.GetComponent(componentType) != null;
        }

        /// <summary>
        /// Deliberately plain reflection rather than <c>AccessTools.TypeByName</c>, which logs a
        /// HarmonyX warning for every miss - and a miss is the normal case when SAIN is absent.
        /// </summary>
        private static Type? ResolveBotComponentType()
        {
            if (_sainLookedUp)
            {
                return _botComponentType;
            }

            _sainLookedUp = true;

            try
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        Type? type = assembly.GetType("SAIN.Components.BotComponent", throwOnError: false);
                        if (type != null)
                        {
                            _botComponentType = type;
                            return _botComponentType;
                        }
                    }
                    catch
                    {
                        // A dynamic assembly that refuses GetType() must not break detection.
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[SoloSquadmate] Could not scan for SAIN: {ex.Message}");
            }

            return _botComponentType;
        }
    }
}
