using System;
using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace soloSquadmate
{
    /// <summary>
    /// Companions are silent by default, which makes them feel like scenery rather than
    /// squadmates. This uses EFT's own phrase system so callouts come out in the bot's real
    /// voice, positioned in 3D - no custom audio.
    ///
    /// Pairs with the spotted-enemy indicators: you hear the contact call and see the
    /// indicator for the same enemy at the same moment.
    /// </summary>
    internal static class CompanionCallouts
    {
        private const float ScanInterval = 0.4f;

        /// <summary>
        /// Per-companion floor between any two callouts, so a busy firefight doesn't turn
        /// into constant chatter.
        /// </summary>
        private const float PerCompanionCooldown = 6f;

        /// <summary>Don't re-announce the same enemy for this long.</summary>
        private const float PerEnemyCooldown = 20f;

        private sealed class CalloutState
        {
            public float LastSpokeAt;
            public float LastHealth = -1f;
            public readonly HashSet<string> AnnouncedEnemies = new HashSet<string>(StringComparer.Ordinal);
        }

        private static readonly Dictionary<string, CalloutState> _state = new Dictionary<string, CalloutState>(StringComparer.Ordinal);
        private static readonly Dictionary<string, float> _enemyAnnouncedAt = new Dictionary<string, float>(StringComparer.Ordinal);

        private static float _nextScanAt;

        public static void Reset()
        {
            _state.Clear();
            _enemyAnnouncedAt.Clear();
            _nextScanAt = 0f;
        }

        public static void Tick()
        {
            if (!Plugin.EnableCallouts.Value || CompanionSpawner.Companions.Count == 0)
            {
                return;
            }

            if (Time.time < _nextScanAt)
            {
                return;
            }

            _nextScanAt = Time.time + ScanInterval;

            try
            {
                foreach (BotOwner companion in CompanionSpawner.Companions)
                {
                    if (companion == null || companion.IsDead || companion.BotState != EBotState.Active)
                    {
                        continue;
                    }

                    CalloutState state = GetState(companion);
                    CheckTookDamage(companion, state);
                    CheckNewContact(companion, state);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Callout scan failed.");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }

        private static CalloutState GetState(BotOwner companion)
        {
            string id = companion.ProfileId ?? string.Empty;
            if (!_state.TryGetValue(id, out CalloutState state))
            {
                state = new CalloutState();
                _state[id] = state;
            }

            return state;
        }

        /// <summary>
        /// Announces an enemy the companion has just laid eyes on, so you get told about
        /// threats it can see and you can't.
        /// </summary>
        private static void CheckNewContact(BotOwner companion, CalloutState state)
        {
            IPlayer? enemy = companion.Memory?.GoalEnemy?.Person;
            if (enemy == null)
            {
                return;
            }

            string enemyId = enemy.ProfileId;
            if (string.IsNullOrEmpty(enemyId) || !state.AnnouncedEnemies.Add(enemyId))
            {
                return;
            }

            // A second companion seeing the same target shouldn't double up the callout.
            if (_enemyAnnouncedAt.TryGetValue(enemyId, out float lastAt) && Time.time - lastAt < PerEnemyCooldown)
            {
                return;
            }

            _enemyAnnouncedAt[enemyId] = Time.time;

            Say(companion, state, EPhraseTrigger.OnFirstContact);
        }

        /// <summary>
        /// Health is polled rather than hooked so this stays independent of damage events,
        /// and the phrase scales with how badly they were hit.
        /// </summary>
        private static void CheckTookDamage(BotOwner companion, CalloutState state)
        {
            var health = companion.GetPlayer?.HealthController;
            if (health == null || !health.IsAlive)
            {
                return;
            }

            var common = health.GetBodyPartHealth(EBodyPart.Common, true);
            float current = common.Current;
            float max = common.Maximum;
            if (max <= 0f)
            {
                return;
            }

            if (state.LastHealth < 0f)
            {
                state.LastHealth = current;
                return;
            }

            float lost = state.LastHealth - current;
            state.LastHealth = current;

            if (lost <= 0f)
            {
                return;
            }

            float remaining = current / max;
            EPhraseTrigger phrase =
                remaining < 0.25f ? EPhraseTrigger.HurtNearDeath :
                remaining < 0.5f ? EPhraseTrigger.HurtHeavy :
                remaining < 0.75f ? EPhraseTrigger.HurtMedium :
                EPhraseTrigger.HurtLight;

            Say(companion, state, phrase);
        }

        /// <summary>
        /// Called when a companion is pulled off a fight by the recall leash, so the break
        /// contact reads as deliberate rather than the bot losing interest.
        /// </summary>
        public static void SayRegrouping(BotOwner companion)
        {
            if (!Plugin.EnableCallouts.Value || companion == null)
            {
                return;
            }

            Say(companion, GetState(companion), EPhraseTrigger.Regroup);
        }

        private static void Say(BotOwner companion, CalloutState state, EPhraseTrigger phrase)
        {
            if (Time.time - state.LastSpokeAt < PerCompanionCooldown)
            {
                return;
            }

            try
            {
                companion.BotTalk?.TrySay(phrase);
                state.LastSpokeAt = Time.time;
            }
            catch
            {
                // Voice can be unavailable while the bot is mid-teardown; not worth logging.
            }
        }
    }
}
