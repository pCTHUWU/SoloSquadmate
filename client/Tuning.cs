namespace soloSquadmate
{
    /// <summary>
    /// Values that were once F12 options but are now fixed. Everything here is set to the
    /// default it shipped with, so behaviour is unchanged by them no longer being editable.
    ///
    /// The F12 menu is deliberately limited to the handful of choices that change how you
    /// play - squad size, roles, difficulty, leash length, and what happens to loot. These
    /// are the internals behind those choices: numbers that were tuned once and shouldn't
    /// need touching, and per-feature switches that only ever existed so a half-finished
    /// feature could be turned off during development.
    ///
    /// To change one, edit it here and rebuild.
    ///
    /// Deliberately <c>static readonly</c> rather than <c>const</c>: a const bool lets the
    /// compiler prove the guard that reads it is dead and strip it, which both floods the
    /// build with unreachable-code warnings and means flipping a value here would silently
    /// fail to bring the code back. These stay real reads.
    /// </summary>
    internal static class Tuning
    {
        // ---- Follow -----------------------------------------------------------------

        /// <summary>
        /// Derived from the leash rather than set independently: the gap between starting
        /// and stopping is what stops the follow layer flicking on and off (which reads as
        /// stuttering), so it has to scale with the leash instead of drifting next to it.
        /// At the default 30m leash this is 15m, exactly what it was as an option.
        /// </summary>
        public static float StopFollowDistance => Plugin.StartFollowDistance.Value * 0.5f;

        public static readonly bool UseFormation = true;
        public static readonly float FormationSpacing = 10f;

        // ---- Combat -----------------------------------------------------------------

        public static readonly bool ShareThreats = true;
        public static readonly bool FriendlyFireSafety = true;
        public static readonly bool CombatRegroup = true;
        public static readonly float CombatRegroupDistance = 15f;
        public static readonly bool CapEngagementRange = true;
        public static readonly float EngagementRange = 100f;
        public static readonly bool WoundedSelfPreservation = true;
        public static readonly bool CompanionSelfCare = true;
        public static readonly bool EnableCallouts = true;

        /// <summary>
        /// Off because "any item" means literally anything: companions fill their rig with
        /// junk and then have no room for a good find.
        /// </summary>
        public static readonly bool CompanionLootAnything = false;

        // ---- Suppression ------------------------------------------------------------

        public static readonly bool SuppressionFire = true;
        public static readonly float SuppressionMaxDistance = 80f;

        /// <summary>
        /// A fraction of capacity, not a round count - 15 rounds is half a 30-round
        /// magazine but a quarter of a 60.
        /// </summary>
        public static readonly float SuppressionMinMagazine = 0.5f;

        public static readonly float SuppressionCooldown = 12f;

        /// <summary>
        /// How stale a sighting may be and still be worth shooting at. This was the single
        /// biggest blocker in testing: at 8 seconds it rejected 427 otherwise-valid
        /// opportunities in one raid, against a median sighting age of 21s.
        /// </summary>
        public static readonly float SuppressionSightingMemory = 20f;

        // ---- Scavenging --------------------------------------------------------------

        public static readonly bool ScavengingEnabled = true;
        public static readonly bool ScavengeForMeds = true;
        public static readonly bool ScavengeForAmmo = true;
        public static readonly float ScavengeMaxDistance = 25f;
        public static readonly int ScavengeMaxItems = 2;
        public static readonly float ScavengeCooldown = 20f;

        // ---- Quality of life ----------------------------------------------------------

        public static readonly bool StuckRecovery = true;
        public static readonly bool NotifyCompanionDeath = true;
        public static readonly bool ShowSpottedEnemies = true;
        public static readonly float SpottedEnemyMaxDistance = 120f;

        // ---- Other-mod integration -----------------------------------------------------
        // All on: each exists to stop another installed mod mistreating companions, and
        // turning one off only reintroduces the problem it was added to fix.

        public static readonly bool ShareGroupId = true;
        public static readonly bool HideCompanionIndicators = true;
        public static readonly bool ExcludeCompanionsFromRoaming = true;

        // ---- Diagnostics ----------------------------------------------------------------
        // Off now that the features they were written for are working. Each logs why a
        // feature declined to act, which is the only way to tell "correctly did nothing"
        // apart from "broken" - switch one back on here if that question comes up again.

        public static readonly bool LogSainChecks = false;
        public static readonly bool LogCorpseMarkerChecks = false;
        public static readonly bool DebugSuppression = false;
        public static readonly bool DebugScavenging = false;
    }
}
