namespace soloSquadmate
{
    /// <summary>
    /// The few internals that are not F12 options.
    ///
    /// This used to be a long list, because the mod used to make a lot of decisions for the ally.
    /// As of 0.3.0 SAIN makes them, so the follow, suppression, scavenging, engagement and
    /// stuck-recovery settings are gone along with the code that read them - deleted rather than
    /// left as dead switches, so nothing here implies a feature that no longer exists.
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
        /// <summary>
        /// Feed the player's threat information to the allies. The one piece of ally behaviour
        /// this mod still drives: vanilla bots react only to what they personally see or hear, so
        /// without this an ally can stand next to you doing nothing while you are shot from a
        /// direction it has not noticed. SAIN does not fix that, because the player is not a bot
        /// it coordinates with.
        /// </summary>
        public static readonly bool ShareThreats = true;

        // ---- Other-mod integration -----------------------------------------------------
        // Both exist to stop another installed mod mistreating an ally, and turning one off only
        // reintroduces the problem it was added to fix. Neither takes behaviour away from SAIN.

        /// <summary>
        /// Give allies the player's group id so other mods recognise them as teammates rather
        /// than as hostile AI.
        /// </summary>
        public static readonly bool ShareGroupId = true;

        /// <summary>
        /// Stop Accessibility Indicators drawing footstep and gear indicators for your own allies
        /// as though they were enemies.
        /// </summary>
        public static readonly bool HideCompanionIndicators = true;

        /// <summary>
        /// Keep Salco's Roaming Bots from assigning roam targets to allies. This is what stops a
        /// second mod steering them, which would mean SAIN was no longer the thing driving.
        /// </summary>
        public static readonly bool ExcludeCompanionsFromRoaming = true;

        // ---- Loot --------------------------------------------------------------------------

        /// <summary>
        /// Seal the corpse of an ally that spawned as a boss role, against you and against AI
        /// looters alike. Ordinary allies stay lootable.
        ///
        /// A boss ally wears kit you cannot get any other way and did nothing to earn it, so a
        /// lootable body turns the Roles menu into a boss-gear vending machine. This keeps the
        /// reason to pick a boss role "I want Killa fighting for me" rather than "I want Killa's
        /// armour". Turning it off restores vanilla behaviour: everything an ally carries is
        /// recoverable.
        /// </summary>
        public static readonly bool SealBossAllyCorpses = true;
    }
}
