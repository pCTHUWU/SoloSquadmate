using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using EFT;
using UnityEngine;

namespace soloSquadmate
{
    /// <summary>
    /// Makes SoloSquadmate defer to SAIN wherever the two overlap.
    ///
    /// <para>
    /// SAIN is a full bot-AI overhaul; this mod only wants companions to follow and stay friendly.
    /// Where both have an opinion, SAIN's is the one that should apply, so the two contested
    /// Harmony patches are demoted to <c>Priority.Low</c> (they run after SAIN's and are skipped
    /// entirely if SAIN cancels the call), and the BigBrain follow layer is pushed below SAIN's
    /// combat layers here.
    /// </para>
    ///
    /// <para>
    /// The layer part cannot be expressed as a Harmony priority: BigBrain picks the highest-priority
    /// layer whose <c>IsActive()</c> is true, so "yield to SAIN" means a *smaller* number than every
    /// SAIN combat layer. Those priorities are configurable inside SAIN, so they are read from its
    /// loaded preset rather than hardcoded — a user who raises SAIN's layers should not silently end
    /// up outranked by ours again.
    /// </para>
    /// </summary>
    internal static class SainIntegration
    {
        private const string SainPluginGuid = "me.sol.sain";

        private static bool _resolved;
        private static bool _present;

        /// <summary>True when SAIN is loaded in this process.</summary>
        public static bool IsPresent
        {
            get
            {
                if (!_resolved)
                {
                    _resolved = true;
                    try
                    {
                        // Two checks because the registry is only populated for plugins BepInEx has
                        // already loaded. The [BepInDependency] on Plugin is what makes SAIN load
                        // first, but the type probe means a detection failure cannot silently put
                        // us back above SAIN if that ordering ever fails to hold.
                        _present = Chainloader.PluginInfos.ContainsKey(SainPluginGuid)
                                   || FindSainPluginType() != null;
                    }
                    catch
                    {
                        _present = false;
                    }
                }

                return _present;
            }
        }

        /// <summary>
        /// The priority the follow layer should register at. Without SAIN this is
        /// <paramref name="standalonePriority"/>, which deliberately sits *above* vanilla's combat
        /// layers so a companion beyond the recall distance breaks off and regroups. With SAIN it
        /// drops below SAIN's lowest combat layer instead, so SAIN decides what a companion does
        /// whenever it has something to do.
        /// </summary>
        public static int GetFollowLayerPriority(int standalonePriority)
        {
            if (!IsPresent)
            {
                return standalonePriority;
            }

            int lowest = ReadLowestSainCombatPriority();
            int yielded = lowest - 1;

            Plugin.Log?.LogInfo(
                $"[SoloSquadmate] SAIN detected; follow layer registering at {yielded} "
                    + $"(below SAIN's lowest combat layer at {lowest}) so SAIN's AI takes precedence. "
                    + "Companions will no longer break off a fight to regroup while SAIN has them engaged.");

            return yielded;
        }

        private static readonly Dictionary<BotOwner, float> _pendingChecks = new Dictionary<BotOwner, float>();

        /// <summary>
        /// Queues a companion for a one-off report of the properties SAIN actually keys on.
        /// <para>
        /// Deferred rather than checked at spawn because SAIN attaches its <c>BotComponent</c> from
        /// its own spawn controller, which may not have run yet — checking immediately would report
        /// a false "SAIN did not take this bot".
        /// </para>
        /// </summary>
        public static void QueueCompanionCheck(BotOwner companion)
        {
            if (companion != null && Tuning.LogSainChecks && IsPresent)
            {
                _pendingChecks[companion] = Time.time + 3f;
            }
        }

        /// <summary>Drains queued checks. Called from the plugin's Update.</summary>
        public static void Tick()
        {
            if (_pendingChecks.Count == 0)
            {
                return;
            }

            foreach (BotOwner companion in _pendingChecks.Keys.ToList())
            {
                if (Time.time < _pendingChecks[companion])
                {
                    continue;
                }

                _pendingChecks.Remove(companion);
                ReportCompanion(companion);
            }
        }

        /// <summary>
        /// Logs the four things that decide whether a companion gets SAIN's AI and which tuning it
        /// gets: the role and difficulty SAIN reads off the profile, whether SAIN has a settings
        /// group for that role, and whether SAIN actually attached its component to the bot.
        /// <para>
        /// SAIN resolves everything from <c>Profile.Info.Settings.Role</c> and
        /// <c>.BotDifficulty</c> (see its <c>BotProfile.SetDiffModifier</c>), so a companion whose
        /// generated profile disagrees with what was requested would silently run on a different
        /// tier — visible nowhere else.
        /// </para>
        /// </summary>
        private static void ReportCompanion(BotOwner companion)
        {
            try
            {
                var settings = companion?.Profile?.Info?.Settings;
                if (settings == null)
                {
                    return;
                }

                string name = companion!.Profile?.Nickname ?? "companion";
                object role = settings.Role;
                object difficulty = settings.BotDifficulty;

                bool hasComponent = false;
                Type? componentType = FindSainType("SAIN.Components.BotComponent");
                if (componentType != null && companion.gameObject != null)
                {
                    hasComponent = companion.gameObject.GetComponent(componentType) != null;
                }

                string tuned = HasSainSettingsFor(role) switch
                {
                    true => "yes",
                    false => "NO - falls back to generic tuning",
                    _ => "unknown",
                };

                // SAIN's difficulty tier comes from the profile, and the profile's difficulty comes
                // from the server generation this mod requested with Companion Difficulty. Comparing
                // them is what proves the toggle actually reaches SAIN rather than being dropped
                // somewhere in generation and silently replaced by the default.
                string configured = Plugin.Difficulty.Value.ToString();
                bool matches = string.Equals(difficulty?.ToString(), configured, StringComparison.OrdinalIgnoreCase);
                string tie = matches
                    ? $"matches Companion Difficulty ({configured})"
                    : $"MISMATCH - Companion Difficulty is '{configured}' but the profile says '{difficulty}'";

                Plugin.Log?.LogInfo(
                    $"[SoloSquadmate] [sain-check] '{name}': role={role} difficulty={difficulty} ({tie}), "
                        + $"SAIN settings for role: {tuned}, SAIN component attached: {(hasComponent ? "yes" : "NO")}.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate] [sain-check] failed; diagnostic only.");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }

        /// <summary>
        /// Whether SAIN's loaded preset has a settings group for this role. Null when the lookup
        /// could not be walked at all, which is different from a confirmed miss.
        /// </summary>
        private static bool? HasSainSettingsFor(object role)
        {
            try
            {
                Type? pluginType = FindSainPluginType();
                object? preset = pluginType == null ? null : ReadStatic(pluginType, "LoadedPreset");
                object? map = Walk(Walk(preset, "BotSettings"), "SAINSettings");

                // Dictionary<WildSpawnType, ...>; IDictionary.Contains boxes the enum key correctly.
                return map is IDictionary dictionary ? dictionary.Contains(role) : (bool?)null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Finds a type by full name in whichever assembly SAIN was loaded from.</summary>
        private static Type? FindSainType(string fullName)
        {
            try
            {
                return FindSainPluginType()?.Assembly.GetType(fullName, throwOnError: false);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Reads SAIN's configured combat-layer priorities. Falls back to SAIN's own shipped
        /// defaults (solo 20, squad 22, extract 24) if the settings chain cannot be walked, since a
        /// wrong-but-low number still yields, which is the point.
        /// </summary>
        private static int ReadLowestSainCombatPriority()
        {
            const int fallback = 20;

            try
            {
                Type? pluginType = FindSainPluginType();
                object? preset = pluginType == null ? null : ReadStatic(pluginType, "LoadedPreset");

                object? layers = Walk(Walk(Walk(preset, "GlobalSettings"), "General"), "Layers");
                if (layers == null)
                {
                    return fallback;
                }

                int lowest = int.MaxValue;
                foreach (string name in new[]
                         {
                             "SAINCombatSoloLayerPriority",
                             "SAINCombatSquadLayerPriority",
                             "SAINExtractLayerPriority",
                         })
                {
                    if (Walk(layers, name) is int value && value < lowest)
                    {
                        lowest = value;
                    }
                }

                return lowest == int.MaxValue ? fallback : lowest;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning(
                    "[SoloSquadmate] Could not read SAIN's layer priorities; using its shipped defaults.");
                Plugin.Log?.LogWarning(ex.Message);
                return fallback;
            }
        }

        private const BindingFlags MemberFlags =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        /// <summary>
        /// Reads a field or property by name, walking the base chain.
        ///
        /// <para>
        /// Deliberately plain reflection rather than <c>AccessTools</c>. AccessTools logs a HarmonyX
        /// warning on every miss, and a helper that probes two member kinds *always* misses one of
        /// them — the property-first version of this printed five
        /// "AccessTools.Property: Could not find property" warnings on every launch while working
        /// perfectly. Swapping the order would not have fixed it, only moved it: SAIN's config
        /// members are fields but the <c>GlobalSettings</c> hop is a property, so either order
        /// leaves at least one miss. Not going through AccessTools is what makes it silent.
        /// </para>
        ///
        /// <para>Fields first, since that is what SAIN's settings objects actually use.</para>
        /// </summary>
        private static object? Walk(object? instance, string member)
        {
            if (instance == null)
            {
                return null;
            }

            for (Type? type = instance.GetType(); type != null; type = type.BaseType)
            {
                FieldInfo? field = type.GetField(member, MemberFlags | BindingFlags.Instance);
                if (field != null)
                {
                    return field.GetValue(instance);
                }

                PropertyInfo? property = type.GetProperty(member, MemberFlags | BindingFlags.Instance);
                if (property != null && property.CanRead)
                {
                    return property.GetValue(instance);
                }
            }

            return null;
        }

        /// <summary>Static equivalent of <see cref="Walk"/>, for <c>SAINPlugin.LoadedPreset</c>.</summary>
        private static object? ReadStatic(Type type, string member)
        {
            for (Type? current = type; current != null; current = current.BaseType)
            {
                FieldInfo? field = current.GetField(member, MemberFlags | BindingFlags.Static);
                if (field != null)
                {
                    return field.GetValue(null);
                }

                PropertyInfo? property = current.GetProperty(member, MemberFlags | BindingFlags.Static);
                if (property != null && property.CanRead)
                {
                    return property.GetValue(null);
                }
            }

            return null;
        }

        /// <summary>
        /// Locates SAIN's plugin type without <c>AccessTools.TypeByName</c>, which logs a warning
        /// when the type is absent — i.e. for every user who does not have SAIN installed.
        /// </summary>
        private static Type? FindSainPluginType()
        {
            try
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type? type = assembly.GetType("SAIN.SAINPlugin", throwOnError: false);
                    if (type != null)
                    {
                        return type;
                    }
                }
            }
            catch
            {
                // A dynamic assembly that refuses GetType() must not break detection.
            }

            return null;
        }
    }
}
