using System;
using System.Collections.Generic;
using EFT;
using EFT.Ballistics;
using UnityEngine;

namespace soloSquadmate
{
    /// <summary>
    /// Vanilla bots only react to enemies they personally see or hear, so a companion can
    /// stand next to you doing nothing while you are being shot from a direction it hasn't
    /// noticed. This feeds the player's own threat information to the companions so they
    /// actually cover the player rather than fighting an unrelated war.
    /// </summary>
    internal static class CompanionThreatSharing
    {
        /// <summary>
        /// Re-reporting the same attacker every frame spams the bot group's enemy logic,
        /// so each attacker is only pushed again after this cooldown.
        /// </summary>
        private const float ReportCooldownSeconds = 2f;

        /// <summary>
        /// Threats the player spots are only shared with companions within this range;
        /// beyond it they're too far away to meaningfully help and would just abandon
        /// their own position.
        /// </summary>
        private const float ShareRadius = 60f;

        private static readonly Dictionary<string, float> _lastReportedAt = new Dictionary<string, float>(StringComparer.Ordinal);

        private static Player? _hookedBoss;
        private static Action<DamageInfo, EBodyPart, float>? _hitHandler;
        private static float _nextAimScanAt;
        private static float _lastBossThreatAt = -999f;

        /// <summary>
        /// How long after the last shot landed on the player they're still considered to be
        /// in a fight. Long enough to cover a reload or a break in line of sight.
        /// </summary>
        private const float BossCombatMemorySeconds = 12f;

        /// <summary>
        /// The player has no bot-style "HaveEnemy" flag, so their combat state is inferred:
        /// either they were shot recently, or a companion is fighting something near them.
        /// </summary>
        public static bool IsBossInCombat()
        {
            if (Time.time - _lastBossThreatAt < BossCombatMemorySeconds)
            {
                return true;
            }

            Player? boss = CompanionSpawner.Boss;
            if (boss == null)
            {
                return false;
            }

            foreach (BotOwner companion in CompanionSpawner.Companions)
            {
                if (companion == null || companion.IsDead || companion.Memory?.HaveEnemy != true)
                {
                    continue;
                }

                IPlayer? enemy = companion.Memory.GoalEnemy?.Person;
                if (enemy != null && Vector3.Distance(enemy.Position, boss.Position) <= ShareRadius)
                {
                    return true;
                }
            }

            return false;
        }

        public static void Reset()
        {
            Unhook();
            _lastReportedAt.Clear();
            _nextAimScanAt = 0f;
            _lastBossThreatAt = -999f;
        }

        public static void HookBoss(Player boss)
        {
            if (boss == null || ReferenceEquals(boss, _hookedBoss))
            {
                return;
            }

            Unhook();

            _hitHandler = (damageInfo, bodyPart, value) => OnBossHit(damageInfo);
            boss.BeingHitAction += _hitHandler;
            _hookedBoss = boss;
        }

        private static void Unhook()
        {
            if (_hookedBoss != null && _hitHandler != null)
            {
                try
                {
                    _hookedBoss.BeingHitAction -= _hitHandler;
                }
                catch
                {
                    // Player may already be destroyed at raid teardown.
                }
            }

            _hookedBoss = null;
            _hitHandler = null;
        }

        /// <summary>
        /// The player getting shot is the strongest possible signal that companions are
        /// looking the wrong way.
        /// </summary>
        private static void OnBossHit(DamageInfo damageInfo)
        {
            try
            {
                IPlayer? attacker = damageInfo.Player?.iPlayer;
                if (attacker == null || IsFriendly(attacker))
                {
                    return;
                }

                _lastBossThreatAt = Time.time;
                ShareThreat(attacker, "you were hit");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Threat share on hit failed.");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }

        /// <summary>
        /// Also share enemies a companion has already found with its squadmates, so one
        /// contact turns the whole group instead of leaving the others idle.
        /// </summary>
        public static void Tick()
        {
            if (!Plugin.ShareThreats.Value || CompanionSpawner.Companions.Count < 2)
            {
                return;
            }

            if (Time.time < _nextAimScanAt)
            {
                return;
            }

            _nextAimScanAt = Time.time + 1f;

            try
            {
                foreach (BotOwner companion in CompanionSpawner.Companions)
                {
                    if (companion == null || companion.IsDead)
                    {
                        continue;
                    }

                    IPlayer? enemy = companion.Memory?.GoalEnemy?.Person;
                    if (enemy == null)
                    {
                        continue;
                    }

                    ShareThreat(enemy, $"'{companion.Profile?.Nickname}' is engaging");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Squad threat share failed.");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }

        private static void ShareThreat(IPlayer attacker, string reason)
        {
            if (!Plugin.ShareThreats.Value || attacker == null)
            {
                return;
            }

            // Never turn the squad against the player or against each other.
            if (IsFriendly(attacker))
            {
                return;
            }

            string attackerId = attacker.ProfileId;
            if (string.IsNullOrEmpty(attackerId))
            {
                return;
            }

            if (_lastReportedAt.TryGetValue(attackerId, out float lastAt) && Time.time - lastAt < ReportCooldownSeconds)
            {
                return;
            }

            _lastReportedAt[attackerId] = Time.time;

            int notified = 0;
            foreach (BotOwner companion in CompanionSpawner.Companions)
            {
                if (companion == null || companion.IsDead || companion.BotState != EBotState.Active)
                {
                    continue;
                }

                // A companion already fighting this exact enemy needs no nudge.
                if (ReferenceEquals(companion.Memory?.GoalEnemy?.Person, attacker))
                {
                    continue;
                }

                if (Vector3.Distance(companion.Position, attacker.Position) > ShareRadius)
                {
                    continue;
                }

                try
                {
                    companion.BotsGroup?.AddEnemy(attacker, EBotEnemyCause.callForHelp1);
                    companion.BotsGroup?.ReportAboutEnemy(attacker, EEnemyPartVisibleType.Sence, companion);
                    notified++;
                }
                catch
                {
                    // Enemy registration can race with bot teardown; skip that companion.
                }
            }

            if (notified > 0)
            {
                Plugin.Log?.LogInfo($"[SoloSquadmate:dev] Shared threat '{attacker.Profile?.Nickname}' with {notified} companion(s) ({reason}).");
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
