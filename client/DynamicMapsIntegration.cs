using System;
using System.Collections;
using System.Collections.Generic;
using DynamicMaps.Data;
using DynamicMaps.DynamicMarkers;
using DynamicMaps.UI.Components;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace soloSquadmate
{
    /// <summary>
    /// Optional integration: shows the companion as a live marker on Dynamic Maps'
    /// map screen, using the same IDynamicMarkerProvider pattern Dynamic Maps uses
    /// for its own built-in markers (player, corpses, backpacks, etc).
    /// Dynamic Maps has no public registration API for third-party providers, so
    /// this reaches into its private provider dictionary via reflection. Everything
    /// here is wrapped defensively so a missing/changed Dynamic Maps install just
    /// disables the marker instead of breaking the mod.
    /// </summary>
    internal sealed class CompanionMarkerProvider : IDynamicMarkerProvider
    {
        private const string Category = "SoloSquadmate (dev) Companion";
        private const string ImagePath = "Markers/arrow.png";
        private static readonly Color MarkerColor = Color.cyan;

        private readonly Dictionary<BotOwner, PlayerMapMarker> _markers = new Dictionary<BotOwner, PlayerMapMarker>();

        public void OnShowInRaid(MapView map) => TryAddMarkers(map);
        public void OnRaidEnd(MapView map) => TryRemoveMarkers();
        public void OnDisable(MapView map) => TryRemoveMarkers();
        public void OnHideInRaid(MapView map) { }
        public void OnShowOutOfRaid(MapView map) { }
        public void OnHideOutOfRaid(MapView map) { }

        public void OnMapChanged(MapView map, MapDef mapDef)
        {
            TryRemoveMarkers();
            TryAddMarkers(map);
        }

        private void TryAddMarkers(MapView map)
        {
            foreach (var bot in CompanionSpawner.Companions)
            {
                if (_markers.ContainsKey(bot) || bot?.GetPlayer == null || bot.IsDead)
                {
                    continue;
                }

                _markers[bot] = map.AddPlayerMarker(bot.GetPlayer, Category, MarkerColor, ImagePath);
            }
        }

        private void TryRemoveMarkers()
        {
            foreach (var marker in _markers.Values)
            {
                marker.ContainingMapView.RemoveMapMarker(marker);
            }

            _markers.Clear();
        }

        /// <summary>
        /// Without this a dead companion's marker stays on the map for the rest of the raid.
        /// </summary>
        public void RemoveMarkerFor(BotOwner companion)
        {
            if (companion == null || !_markers.TryGetValue(companion, out PlayerMapMarker marker))
            {
                return;
            }

            try
            {
                marker.ContainingMapView.RemoveMapMarker(marker);
            }
            catch
            {
                // Map view may already be torn down.
            }

            _markers.Remove(companion);
        }
    }

    internal static class DynamicMapsIntegration
    {
        private static bool _registered;
        private static CompanionMarkerProvider? _provider;

        public static void RemoveMarkerFor(BotOwner companion)
        {
            _provider?.RemoveMarkerFor(companion);
        }

        public static void TryRegisterOnce()
        {
            if (_registered || !Plugin.ShowOnDynamicMaps.Value)
            {
                return;
            }

            try
            {
                var mapScreen = DynamicMaps.Plugin.Instance?.Map;
                if (mapScreen == null)
                {
                    Plugin.Log?.LogInfo("[SoloSquadmate:dev] Dynamic Maps not ready yet, skipping marker integration for now.");
                    return;
                }

                var providersField = AccessTools.Field(mapScreen.GetType(), "_dynamicMarkerProviders");
                if (providersField?.GetValue(mapScreen) is not IDictionary providers)
                {
                    Plugin.Log?.LogWarning("[SoloSquadmate:dev] Dynamic Maps provider registry not found; skipping marker integration.");
                    return;
                }

                _provider = new CompanionMarkerProvider();
                providers[typeof(CompanionMarkerProvider)] = _provider;
                _registered = true;

                Plugin.Log?.LogInfo("[SoloSquadmate:dev] Registered companion marker with Dynamic Maps.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate:dev] Failed to integrate with Dynamic Maps (non-fatal).");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }
    }
}
