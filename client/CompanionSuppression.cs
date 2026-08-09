using System;
using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace soloSquadmate
{
    /// <summary>
    /// Fills the gap where a companion knows exactly where an enemy is but will not shoot because
    /// it cannot currently see them - behind cover, through foliage, or holding an angle. Vanilla
    /// bots simply wait that out, which is why a companion can stand next to you doing nothing
    /// while you are pinned.
    ///
    /// This does not implement suppression. EFT already ships the whole mechanism
    /// (<c>BotSuppressShoot</c>, which BotOwner.UpdateManual pumps every frame) and uses it for
    /// bosses and assault strategies; it is simply never initialised for an ordinary PMC standing
    /// around. All this does is decide when a companion should start a burst and hand the native
    /// system a point to shoot at, in the same "switch on behaviour the game already has" spirit as
    /// CompanionTuning.
    ///
    /// Deliberately does not touch combat decision-making: it only acts on companions that have no
    /// visible target, so vanilla keeps ownership of every fight it is actually able to fight.
    /// </summary>
    internal static class CompanionSuppression
    {
        /// <summary>
        /// How stale a sighting may be before the remembered position is no longer worth shooting
        /// at. Past this the enemy has usually moved and the burst is just noise.
        /// </summary>
        private const float SightingMemorySeconds = 8f;

        /// <summary>Hard cap on a single burst, in case the native system never reports complete.</summary>
        private const float MaxBurstSeconds = 6f;

        /// <summary>Don't bother suppressing something practically on top of the companion.</summary>
        private const float MinSuppressDistance = 8f;

        /// <summary>Evaluation rate. Suppression is a decision, not something needing per-frame work.</summary>
        private const float ScanInterval = 0.5f;

        private sealed class State
        {
            public float BurstStartedAt;
            public float NextAllowedAt;
            public bool Active;

            /// <summary>Last reported reason for declining, so the diagnostic logs transitions rather than every tick.</summary>
            public string? LastDecline;
        }

        private static readonly Dictionary<string, State> _states = new Dictionary<string, State>(StringComparer.Ordinal);
        private static float _nextScanAt;

        public static void Reset()
        {
            _states.Clear();
            _nextScanAt = 0f;
        }

        public static void Tick()
        {
            if (!Plugin.SuppressionFire.Value || CompanionSpawner.Companions.Count == 0)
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

                    Evaluate(companion);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Suppression scan failed.");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }

        private static void Evaluate(BotOwner companion)
        {
            string id = companion.ProfileId;
            if (string.IsNullOrEmpty(id))
            {
                return;
            }

            if (!_states.TryGetValue(id, out State state))
            {
                state = new State();
                _states[id] = state;
            }

            var suppress = companion.SuppressShoot;
            if (suppress == null)
            {
                return;
            }

            // Let a burst that's already running finish on its own terms before considering another.
            if (state.Active)
            {
                bool finished = suppress.Complete || Time.time - state.BurstStartedAt >= MaxBurstSeconds;
                if (!finished)
                {
                    return;
                }

                state.Active = false;
                state.NextAllowedAt = Time.time + Mathf.Max(1f, Plugin.SuppressionCooldown.Value);
                return;
            }

            if (Time.time < state.NextAllowedAt)
            {
                return;
            }

            if (!ShouldSuppress(companion, out Vector3 point, out string decline))
            {
                // Silence is otherwise indistinguishable from broken: the gate chain is long, and
                // any single link failing means nothing happens and nothing is logged. Reporting
                // only the first failing gate, and only when it changes, turns one raid into a
                // readable trace of why suppression never fired.
                if (Plugin.DebugSuppression.Value && decline != state.LastDecline)
                {
                    state.LastDecline = decline;
                    Plugin.Log?.LogInfo($"[SoloSquadmate:dev] suppression declined for '{companion.Profile?.Nickname}': {decline}");
                }

                return;
            }

            state.LastDecline = null;

            // null = let the native system suppress from where the bot already is. PIT Fireteam
            // passes null on this same EFT build; supplying a cover point would make the companion
            // reposition, which belongs to vanilla's combat logic rather than here.
            if (!suppress.InitToPoint(point, null))
            {
                // Refused (no lane, bad point). Back off rather than retrying every scan.
                state.NextAllowedAt = Time.time + Mathf.Max(1f, Plugin.SuppressionCooldown.Value);
                return;
            }

            state.Active = true;
            state.BurstStartedAt = Time.time;

            Plugin.Log?.LogInfo(
                $"[SoloSquadmate:dev] '{companion.Profile?.Nickname}' suppressing a remembered position "
                    + $"{Vector3.Distance(companion.Position, point):F0}m out.");
        }

        private static bool ShouldSuppress(BotOwner companion, out Vector3 point, out string decline)
        {
            point = Vector3.zero;
            decline = string.Empty;

            // Only worth doing while the player is actually in a fight. Outside one, a companion
            // firing at a remembered position is just giving your position away.
            if (!CompanionThreatSharing.IsBossInCombat())
            {
                decline = "you are not in combat";
                return false;
            }

            EnemyInfo? enemy = companion.Memory?.GoalEnemy;
            if (enemy == null || enemy.Person == null)
            {
                decline = "no known enemy";
                return false;
            }

            // The whole point is covering a target the bot cannot engage normally. If it can see
            // the enemy, vanilla will shoot at it properly and should be left alone.
            if (enemy.IsVisible)
            {
                decline = "enemy is visible (vanilla is shooting it)";
                return false;
            }

            if (!enemy.HaveSeen)
            {
                decline = "enemy never actually seen";
                return false;
            }

            float staleness = Time.time - enemy.TimeLastSeen;
            if (staleness > SightingMemorySeconds)
            {
                decline = $"sighting too stale ({staleness:F0}s > {SightingMemorySeconds:F0}s)";
                return false;
            }

            if (!enemy.EnemyLastPositionCheck)
            {
                decline = "no usable last-known position";
                return false;
            }

            Vector3 target = enemy.EnemyLastPosition;
            if (!IsFinite(target))
            {
                decline = "last-known position is not a finite point";
                return false;
            }

            float distance = Vector3.Distance(companion.Position, target);
            if (distance < MinSuppressDistance)
            {
                decline = $"target too close ({distance:F0}m < {MinSuppressDistance:F0}m)";
                return false;
            }

            if (distance > Plugin.SuppressionMaxDistance.Value)
            {
                decline = $"target too far ({distance:F0}m > {Plugin.SuppressionMaxDistance.Value:F0}m)";
                return false;
            }

            if (!HasSuppressionWeapon(companion, out string weaponDecline))
            {
                decline = weaponDecline;
                return false;
            }

            // Same lane geometry the fire-safety patch uses, run against the remembered position
            // rather than a visible target - a burst into cover is exactly the case where somebody
            // walking through the lane would get hit.
            Vector3 muzzle = companion.WeaponRoot != null
                ? companion.WeaponRoot.position
                : companion.Position + Vector3.up * 1.2f;

            if (FriendlyLane.IsBlocked(companion, muzzle, target))
            {
                decline = "a friendly is in the firing lane";
                return false;
            }

            point = target;
            return true;
        }

        /// <summary>
        /// Suppression means sustained pressure, so it needs an automatic weapon with rounds to
        /// spare. A bolt-action emptying itself into a wall is worse than doing nothing.
        ///
        /// The important gate is the spare magazine, not the loaded one. Suppression is by
        /// definition speculative - it is fired at a place rather than a target - so it must only
        /// ever spend ammo the companion can replace. Without that check a companion on its last
        /// magazine will happily dump it into cover and then be dry for the fight that matters.
        /// </summary>
        private static bool HasSuppressionWeapon(BotOwner companion, out string decline)
        {
            decline = string.Empty;

            var weapons = companion.WeaponManager;
            if (weapons == null || weapons.Reload == null)
            {
                decline = "no weapon manager";
                return false;
            }

            if (!weapons.IsWeaponReady)
            {
                decline = "weapon not ready";
                return false;
            }

            if (weapons.Reload.Reloading)
            {
                decline = "reloading";
                return false;
            }

            if (!weapons.IsNowAutomatic)
            {
                decline = "weapon is not firing automatic";
                return false;
            }

            Weapon? current = weapons.CurrentWeapon;
            if (current == null)
            {
                decline = "no current weapon";
                return false;
            }

            // Chamber, shotgun and internal-magazine weapons don't reliably report magazine-style
            // counts, so the ratio below would be meaningless for them. They're poor suppression
            // tools anyway - skip rather than judge them on a number that may not mean anything.
            if (current.ReloadMode != Weapon.EReloadMode.ExternalMagazine &&
                current.ReloadMode != Weapon.EReloadMode.ExternalMagazineWithInternalReloadSupport)
            {
                decline = $"weapon is not magazine-fed ({current.ReloadMode})";
                return false;
            }

            // A flat round count is the wrong unit across weapons: 15 rounds is half a 30-round
            // magazine but a quarter of a 60. Capacity comes from the fitted magazine, falling back
            // to the weapon's default when there isn't one.
            Magazine? magazine = current.GetCurrentMagazine();
            int capacity = magazine != null ? magazine.MaxCount : current.GetMaxMagazineCount();
            if (capacity <= 0)
            {
                decline = "weapon reports no magazine capacity";
                return false;
            }

            int loaded = current.GetCurrentMagazineCount();
            float loadedFraction = (float)loaded / capacity;
            if (loadedFraction < Plugin.SuppressionMinMagazine.Value)
            {
                decline = $"magazine too low ({loaded}/{capacity}, needs {Plugin.SuppressionMinMagazine.Value:P0})";
                return false;
            }

            // Null means nothing left to reload with - this is the companion's last magazine.
            if (weapons.Reload.GetMagazineForReload(current) == null)
            {
                decline = "no spare magazine in reserve";
                return false;
            }

            return true;
        }

        private static bool IsFinite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z)
                && !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
        }
    }
}
