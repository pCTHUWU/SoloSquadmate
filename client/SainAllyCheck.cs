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
    /// Checked on a delay because SAIN attaches from its own spawn controller, which has not
    /// necessarily run by the time the ally is finalised.
    /// </summary>
    internal static class SainAllyCheck
    {
        /// <summary>Long enough for SAIN's spawn controller to have run; short enough to be a startup line.</summary>
        private const float CheckDelaySeconds = 5f;

        private sealed class PendingCheck
        {
            public PendingCheck(BotOwner bot, float dueAt)
            {
                Bot = bot;
                DueAt = dueAt;
            }

            public BotOwner Bot { get; }

            public float DueAt { get; }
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
                _pending.Add(new PendingCheck(bot, Time.time + CheckDelaySeconds));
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
                if (Time.time < pending.DueAt)
                {
                    continue;
                }

                _pending.RemoveAt(i);
                Report(pending.Bot);
            }
        }

        private static void Report(BotOwner bot)
        {
            try
            {
                if (bot == null || bot.IsDead)
                {
                    return;
                }

                string name = bot.Profile?.Nickname ?? "ally";
                Type? componentType = ResolveBotComponentType();

                if (componentType == null)
                {
                    Plugin.Log?.LogWarning(
                        $"[SoloSquadmate] SAIN is not installed, so '{name}' is running on vanilla brain AI. "
                            + "This mod delegates all ally behaviour to SAIN; without it an ally will not act like one.");
                    return;
                }

                if (HasComponent(bot, componentType))
                {
                    Plugin.Log?.LogInfo($"[SoloSquadmate] SAIN is driving '{name}'.");
                    return;
                }

                Plugin.Log?.LogWarning(
                    $"[SoloSquadmate] SAIN did NOT attach to '{name}' (brain '{bot.Brain?.BaseBrain?.ShortName()}'). "
                        + "It is running on vanilla brain AI, not SAIN. Check SAIN's log for "
                        + "'Destroying SAIN for this bot' - its preset may not cover this brain. Pick a different role.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate] SAIN ally check failed (non-fatal).");
                Plugin.Log?.LogWarning(ex.Message);
            }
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
