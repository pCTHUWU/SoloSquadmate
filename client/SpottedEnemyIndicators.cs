using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace soloSquadmate
{
    /// <summary>
    /// Turns companions into spotters: any enemy one of them can currently see gets an
    /// on-screen directional indicator, so you learn about threats your companion has eyes
    /// on but you don't.
    ///
    /// Rendering is delegated to Accessibility Indicators' own indicator UI so these match
    /// the sound indicators already on screen instead of introducing a second visual
    /// language. Without that mod installed this feature simply stays off.
    /// </summary>
    internal static class SpottedEnemyIndicators
    {
        /// <summary>
        /// How often the companions' vision is polled. The indicator UI fades on its own,
        /// so re-pinging at roughly the fade rate keeps a seen enemy lit continuously
        /// without stacking duplicates every frame.
        /// </summary>
        private const float ScanInterval = 0.5f;

        private static readonly Dictionary<string, float> _lastPingedAt = new Dictionary<string, float>(StringComparer.Ordinal);

        private static bool _resolved;
        private static MethodInfo? _prepareShot;
        private static object? _indicatorsInstance;
        private static float _nextScanAt;

        public static void Reset()
        {
            _lastPingedAt.Clear();
            _nextScanAt = 0f;
        }

        public static void Tick()
        {
            if (!Plugin.ShowSpottedEnemies.Value || CompanionSpawner.Companions.Count == 0)
            {
                return;
            }

            if (Time.time < _nextScanAt)
            {
                return;
            }

            _nextScanAt = Time.time + ScanInterval;

            if (!TryResolveIndicatorApi())
            {
                return;
            }

            Player? boss = CompanionSpawner.Boss;
            if (boss == null)
            {
                return;
            }

            try
            {
                float maxDistance = Plugin.SpottedEnemyMaxDistance.Value;

                foreach (BotOwner companion in CompanionSpawner.Companions)
                {
                    if (companion == null || companion.IsDead || companion.BotState != EBotState.Active)
                    {
                        continue;
                    }

                    foreach (KeyValuePair<IPlayer, EnemyInfo> pair in EnumerateEnemies(companion))
                    {
                        EnemyInfo info = pair.Value;
                        if (info == null || !info.IsVisible)
                        {
                            continue;
                        }

                        IPlayer enemy = pair.Key;
                        if (enemy == null || IsFriendly(enemy))
                        {
                            continue;
                        }

                        Vector3 enemyPosition = enemy.Position;
                        if (Vector3.Distance(boss.Position, enemyPosition) > maxDistance)
                        {
                            continue;
                        }

                        Ping(enemy, enemyPosition);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Spotted-enemy scan failed.");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }

        /// <summary>
        /// The bot's own AI adds and removes enemies from this dictionary on its update
        /// thread, so it's snapshotted rather than iterated live - otherwise a contact
        /// appearing mid-scan throws a "collection was modified" exception.
        /// </summary>
        private static List<KeyValuePair<IPlayer, EnemyInfo>> EnumerateEnemies(BotOwner companion)
        {
            var snapshot = new List<KeyValuePair<IPlayer, EnemyInfo>>();

            try
            {
                var infos = companion.EnemiesController?.EnemyInfos;
                if (infos == null)
                {
                    return snapshot;
                }

                foreach (KeyValuePair<IPlayer, EnemyInfo> pair in infos)
                {
                    snapshot.Add(pair);
                }
            }
            catch (InvalidOperationException)
            {
                // Enemy list changed underneath us; whatever we gathered is still usable.
            }

            return snapshot;
        }

        private static void Ping(IPlayer enemy, Vector3 position)
        {
            string enemyId = enemy.ProfileId;
            if (string.IsNullOrEmpty(enemyId))
            {
                return;
            }

            if (_lastPingedAt.TryGetValue(enemyId, out float lastAt) && Time.time - lastAt < ScanInterval)
            {
                return;
            }

            _lastPingedAt[enemyId] = Time.time;

            try
            {
                // (worldPosition, ownerId, isFriendly) - false so it uses the enemy colour.
                _prepareShot!.Invoke(_indicatorsInstance, new object[] { position, enemyId, false });
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Failed to draw spotted-enemy indicator; disabling for this raid.");
                Plugin.Log?.LogWarning(ex.Message);
                _prepareShot = null;
            }
        }

        /// <summary>
        /// Resolved lazily and only once: Accessibility Indicators may load after us, and
        /// its indicator entry point may be static or instance depending on build.
        /// </summary>
        private static bool TryResolveIndicatorApi()
        {
            if (_prepareShot != null)
            {
                return true;
            }

            if (_resolved)
            {
                return false;
            }

            _resolved = true;

            try
            {
                Type? type = AccessTools.TypeByName("AccessibilityIndicators.IndicatorUI.Indicators");
                if (type == null)
                {
                    Plugin.Log?.LogInfo("[SoloSquadmate:dev] Accessibility Indicators not installed; spotted-enemy indicators disabled.");
                    return false;
                }

                MethodInfo? method = AccessTools.Method(type, "PrepareShot");
                if (method == null)
                {
                    Plugin.Log?.LogWarning("[SoloSquadmate:dev] Accessibility Indicators' indicator entry point not found; spotted-enemy indicators disabled.");
                    return false;
                }

                if (!method.IsStatic)
                {
                    _indicatorsInstance = UnityEngine.Object.FindObjectOfType(type)
                        ?? AccessTools.CreateInstance(type);

                    if (_indicatorsInstance == null)
                    {
                        Plugin.Log?.LogWarning("[SoloSquadmate:dev] Could not obtain an Accessibility Indicators instance; spotted-enemy indicators disabled.");
                        return false;
                    }
                }

                _prepareShot = method;
                Plugin.Log?.LogInfo("[SoloSquadmate:dev] Spotted-enemy indicators enabled via Accessibility Indicators.");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Failed to hook Accessibility Indicators for spotted enemies (non-fatal).");
                Plugin.Log?.LogWarning(ex.Message);
                return false;
            }
        }

        private static bool IsFriendly(IPlayer candidate)
        {
            Player? boss = CompanionSpawner.Boss;
            if (boss != null && candidate.ProfileId == boss.ProfileId)
            {
                return true;
            }

            foreach (BotOwner companion in CompanionSpawner.Companions)
            {
                if (companion != null && companion.ProfileId == candidate.ProfileId)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
