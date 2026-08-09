using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace soloSquadmate
{
    /// <summary>
    /// Need-driven corpse scavenging. Vanilla bot looting is a price-and-rarity equipment sweep
    /// (see EBotLootState) - it has no concept of "I am bleeding and have nothing to stop it with",
    /// so a companion that runs out of bandages simply bleeds out next to a body carrying three.
    ///
    /// Deliberately narrow: only meds and magazines, both of which land in pockets or the rig
    /// through EFT's ordinary pickup placement. Weapons are excluded on purpose - BotWeaponSelector
    /// and BotWeaponManager cache per-slot weapon state, so moving a weapon item without rebuilding
    /// that state leaves reload and fire-mode pointing at the old gun.
    ///
    /// Need detection reuses the bot's own judgement rather than reimplementing it:
    /// BotFirstAid.IsBleeding / HaveSmth2Use is vanilla's own "I am hurt and have nothing to use",
    /// and CanHealDamageEffectType is vanilla's own "would this item treat that".
    /// </summary>
    internal static class CompanionScavenging
    {
        private const float ScanInterval = 0.75f;

        /// <summary>Close enough to reach into the body.</summary>
        private const float ReachDistance = 1.6f;

        /// <summary>Give up on a corpse that can't be reached in this long - it's probably unpathable.</summary>
        private const float TripTimeoutSeconds = 20f;

        /// <summary>
        /// Scavenging only happens while the companion is already near you. Past this it would be
        /// fighting the follow layer, which is trying to bring it home at the same time.
        /// </summary>
        private static float MaxDistanceFromPlayer =>
            Mathf.Max(Plugin.StopFollowDistance.Value, Plugin.FormationSpacing.Value) + 5f;

        private enum Phase
        {
            Idle,
            Moving,
        }

        private sealed class State
        {
            public Phase Phase;
            public Corpse? Target;
            public float StartedAt;
            public float NextAllowedAt;

            /// <summary>Corpses already checked and found wanting, so they aren't retried forever.</summary>
            public readonly HashSet<int> Exhausted = new HashSet<int>();

            /// <summary>Last reported reason for not scavenging, so the diagnostic logs transitions only.</summary>
            public string? LastDecline;
        }

        private static readonly Dictionary<string, State> _states = new Dictionary<string, State>(StringComparer.Ordinal);

        /// <summary>Corpse instance id -> companion profile id, so two companions don't race the same body.</summary>
        private static readonly Dictionary<int, string> _reserved = new Dictionary<int, string>();

        private static float _nextScanAt;

        public static void Reset()
        {
            _states.Clear();
            _reserved.Clear();
            _nextScanAt = 0f;
        }

        public static void Tick()
        {
            if (!Plugin.ScavengingEnabled.Value || CompanionSpawner.Companions.Count == 0)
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
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Scavenging scan failed.");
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

            // Looting during a firefight is how a companion gets shot in the back of the head. Any
            // hint of combat cancels the trip immediately and hands the bot back to its own brain.
            if (companion.Memory?.HaveEnemy == true || CompanionThreatSharing.IsBossInCombat())
            {
                Abandon(state, id);
                Report(state, companion, "in combat");
                return;
            }

            if (state.Phase == Phase.Moving)
            {
                ContinueTrip(companion, state, id);
                return;
            }

            if (Time.time < state.NextAllowedAt)
            {
                Report(state, companion, "cooling down since the last trip");
                return;
            }

            ScavengeNeed need = GetNeed(companion);
            if (need == ScavengeNeed.None)
            {
                Report(state, companion, "no need - carrying usable meds and a spare magazine");
                return;
            }

            Corpse? corpse = FindCorpse(companion, state, need);
            if (corpse == null)
            {
                // The world corpse count separates "nothing nearby" from "we are reading the wrong
                // collection entirely", which is the main unverified assumption in this file.
                int worldCorpses = EnumerateCorpses().Count();
                Report(
                    state,
                    companion,
                    $"needs {DescribeNeed(need)} but no reachable body has any "
                        + $"({worldCorpses} corpse(s) known to the world, {state.Exhausted.Count} already ruled out)");

                // Nothing useful in reach; don't rescan every tick.
                state.NextAllowedAt = Time.time + Mathf.Max(2f, Plugin.ScavengeCooldown.Value);
                return;
            }

            state.LastDecline = null;

            _reserved[corpse.GetInstanceID()] = id;
            state.Target = corpse;
            state.Phase = Phase.Moving;
            state.StartedAt = Time.time;

            Plugin.Log?.LogInfo(
                $"[SoloSquadmate:dev] '{companion.Profile?.Nickname}' going for {DescribeNeed(need)} "
                    + $"on a body {Vector3.Distance(companion.Position, corpse.transform.position):F0}m away.");
        }

        private static void ContinueTrip(BotOwner companion, State state, string id)
        {
            Corpse? corpse = state.Target;
            if (corpse == null || corpse.gameObject == null)
            {
                Abandon(state, id);
                return;
            }

            if (Time.time - state.StartedAt > TripTimeoutSeconds)
            {
                state.Exhausted.Add(corpse.GetInstanceID());
                Plugin.Log?.LogInfo($"[SoloSquadmate:dev] '{companion.Profile?.Nickname}' gave up reaching a body.");
                Abandon(state, id);
                return;
            }

            // The need can disappear mid-trip - someone else's grenade, a teammate heal, a reload.
            ScavengeNeed need = GetNeed(companion);
            if (need == ScavengeNeed.None)
            {
                Abandon(state, id);
                return;
            }

            Vector3 corpsePos = corpse.transform.position;
            if (Vector3.Distance(companion.Position, corpsePos) > ReachDistance)
            {
                companion.GoToPoint(corpsePos, true, ReachDistance, false, false);
                return;
            }

            companion.Steering.LookToPoint(corpsePos);

            int taken = TakeFromCorpse(companion, corpse, need);
            if (taken == 0)
            {
                state.Exhausted.Add(corpse.GetInstanceID());
            }

            state.NextAllowedAt = Time.time + Mathf.Max(2f, Plugin.ScavengeCooldown.Value);
            Abandon(state, id);
        }

        /// <summary>
        /// Scavenging correctly does nothing most of the time, which makes "working" and "broken"
        /// look identical from the log. Reporting the first blocking reason, and only when it
        /// changes, makes a single raid readable without drowning it in per-tick noise.
        /// </summary>
        private static void Report(State state, BotOwner companion, string reason)
        {
            if (!Plugin.DebugScavenging.Value || reason == state.LastDecline)
            {
                return;
            }

            state.LastDecline = reason;
            Plugin.Log?.LogInfo($"[SoloSquadmate:dev] scavenging declined for '{companion.Profile?.Nickname}': {reason}");
        }

        private static void Abandon(State state, string companionId)
        {
            if (state.Target != null)
            {
                int key = state.Target.GetInstanceID();
                if (_reserved.TryGetValue(key, out string owner) && owner == companionId)
                {
                    _reserved.Remove(key);
                }
            }

            state.Target = null;
            state.Phase = Phase.Idle;
        }

        // --- need ------------------------------------------------------------------------------

        [Flags]
        private enum ScavengeNeed
        {
            None = 0,
            Meds = 1,
            Ammo = 2,
        }

        private static ScavengeNeed GetNeed(BotOwner companion)
        {
            ScavengeNeed need = ScavengeNeed.None;

            if (Plugin.ScavengeForMeds.Value && NeedsMeds(companion))
            {
                need |= ScavengeNeed.Meds;
            }

            if (Plugin.ScavengeForAmmo.Value && NeedsAmmo(companion))
            {
                need |= ScavengeNeed.Ammo;
            }

            return need;
        }

        /// <summary>
        /// Vanilla's own signals: it is bleeding, and its first-aid system reports nothing it can
        /// use. If it had something usable it would already be applying it, since CompanionTuning
        /// enables CAN_USE_MEDS and clears the secure-container-only restriction.
        /// </summary>
        private static bool NeedsMeds(BotOwner companion)
        {
            var firstAid = companion.Medecine?.FirstAid;
            return firstAid != null && firstAid.IsBleeding && !firstAid.HaveSmth2Use;
        }

        /// <summary>No spare magazine left means the current one is all the companion has.</summary>
        private static bool NeedsAmmo(BotOwner companion)
        {
            var weapons = companion.WeaponManager;
            if (weapons?.Reload == null || weapons.CurrentWeapon == null)
            {
                return false;
            }

            if (weapons.CurrentWeapon.ReloadMode != Weapon.EReloadMode.ExternalMagazine &&
                weapons.CurrentWeapon.ReloadMode != Weapon.EReloadMode.ExternalMagazineWithInternalReloadSupport)
            {
                return false;
            }

            return weapons.Reload.GetMagazineForReload(weapons.CurrentWeapon) == null;
        }

        private static string DescribeNeed(ScavengeNeed need)
        {
            if (need.HasFlag(ScavengeNeed.Meds) && need.HasFlag(ScavengeNeed.Ammo)) return "meds and ammo";
            return need.HasFlag(ScavengeNeed.Meds) ? "meds" : "ammo";
        }

        // --- corpses ---------------------------------------------------------------------------

        /// <summary>
        /// Corpses live in <c>GameWorld.LootItems</c> - <c>Corpse</c> derives from <c>LootItem</c>.
        /// The first version of this read <c>ObservedPlayersCorpses</c>, which only holds corpses
        /// of observed networked players and is empty in a single-player raid: the diagnostic
        /// reported "0 corpse(s) known to the world" on a map with bodies on the ground.
        /// </summary>
        private static IEnumerable<Corpse> EnumerateCorpses()
        {
            var loot = Singleton<GameWorld>.Instance?.LootItems;
            if (loot == null)
            {
                yield break;
            }

            for (int i = 0; i < loot.Count; i++)
            {
                if (loot.GetByIndex(i) is Corpse corpse)
                {
                    yield return corpse;
                }
            }
        }

        private static Corpse? FindCorpse(BotOwner companion, State state, ScavengeNeed need)
        {
            Player? boss = CompanionSpawner.Boss;
            Corpse? best = null;
            float bestDistance = float.MaxValue;

            foreach (Corpse corpse in EnumerateCorpses())
            {
                if (corpse == null || corpse.gameObject == null)
                {
                    continue;
                }

                int key = corpse.GetInstanceID();
                if (state.Exhausted.Contains(key))
                {
                    continue;
                }

                if (_reserved.TryGetValue(key, out string owner) && owner != companion.ProfileId)
                {
                    continue;
                }

                Vector3 pos = corpse.transform.position;

                float fromCompanion = Vector3.Distance(companion.Position, pos);
                if (fromCompanion > Plugin.ScavengeMaxDistance.Value || fromCompanion >= bestDistance)
                {
                    continue;
                }

                // Never let a body drag a companion away from you.
                if (boss != null && Vector3.Distance(boss.Position, pos) > MaxDistanceFromPlayer)
                {
                    continue;
                }

                if (!FindWanted(companion, corpse, need).Any())
                {
                    state.Exhausted.Add(key);
                    continue;
                }

                best = corpse;
                bestDistance = fromCompanion;
            }

            return best;
        }

        private static IEnumerable<Item> FindWanted(BotOwner companion, Corpse corpse, ScavengeNeed need)
        {
            if (corpse.ItemOwner?.RootItem is not InventoryEquipment root)
            {
                yield break;
            }

            var firstAid = companion.Medecine?.FirstAid;
            Weapon? weapon = companion.WeaponManager?.CurrentWeapon;

            foreach (Item item in root.GetAllItems())
            {
                if (item == null || ReferenceEquals(item, root))
                {
                    continue;
                }

                if (need.HasFlag(ScavengeNeed.Meds) && firstAid != null && item is Meds meds && TreatsBleed(firstAid, meds))
                {
                    yield return item;
                    continue;
                }

                if (need.HasFlag(ScavengeNeed.Ammo) && weapon != null && item is Magazine magazine &&
                    magazine.Count > 0 && FitsWeapon(weapon, magazine))
                {
                    yield return item;
                }
            }
        }

        /// <summary>
        /// Vanilla decides whether an item treats a bleed. Both bleed types are tried because the
        /// specific one is held in private state; taking a heavy-bleed kit for a light bleed is a
        /// harmless overshoot, and the reverse simply won't match.
        /// </summary>
        private static bool TreatsBleed(BotFirstAid firstAid, Meds meds)
        {
            try
            {
                return firstAid.CanHealDamageEffectType(meds, EDamageEffectType.HeavyBleeding)
                    || firstAid.CanHealDamageEffectType(meds, EDamageEffectType.LightBleeding);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Compatibility is decided by the weapon's own magazine-slot filters rather than by
        /// reimplementing calibre matching, so a magazine that merely shares a calibre but doesn't
        /// fit the weapon is correctly rejected.
        /// </summary>
        private static bool FitsWeapon(Weapon weapon, Magazine magazine)
        {
            try
            {
                Slot? slot = weapon.GetMagazineSlot();
                if (slot?.Filters == null)
                {
                    return false;
                }

                foreach (ItemFilter filter in slot.Filters)
                {
                    if (filter.CheckItemFilter(magazine))
                    {
                        return true;
                    }
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        // --- taking ----------------------------------------------------------------------------

        private static int TakeFromCorpse(BotOwner companion, Corpse corpse, ScavengeNeed need)
        {
            var inventory = companion.GetPlayer?.InventoryController;
            if (inventory == null)
            {
                return 0;
            }

            int taken = 0;

            // Snapshot first: the transactions below mutate the corpse inventory we'd be iterating.
            foreach (Item item in FindWanted(companion, corpse, need).Take(Plugin.ScavengeMaxItems.Value))
            {
                if (!TryTake(companion, inventory, item))
                {
                    continue;
                }

                taken++;
                Plugin.Log?.LogInfo(
                    $"[SoloSquadmate:dev] '{companion.Profile?.Nickname}' took {item.LocalizedName()} off a body.");
            }

            return taken;
        }

        private static bool TryTake(BotOwner companion, InventoryController inventory, Item item)
        {
            try
            {
                // ItemManipulator is this build's inventory-move entry point. Older EFT called the
                // same thing InteractionsHandlerClass, which no longer exists here.
                var place = ItemManipulator.QuickFindAppropriatePlace(
                    item,
                    inventory,
                    new CompoundItem[] { inventory.Inventory.Equipment },
                    ItemManipulator.EMoveItemOrder.PickUp,
                    true);

                if (!place.Succeeded || !inventory.CanExecute(place.Value))
                {
                    return false;
                }

                inventory.TryRunNetworkTransaction(place, null);

                // The bot caches what meds it has; without this it keeps believing it has nothing.
                companion.Medecine?.RefreshCurMeds();
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[SoloSquadmate:dev] Scavenge pickup failed: {ex.Message}");
                return false;
            }
        }
    }
}
