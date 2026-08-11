using System;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;

namespace soloSquadmate
{
    /// <summary>
    /// Reports, at the moment a companion dies, everything Dynamic Maps needs in order to draw its
    /// body as a friendly corpse.
    ///
    /// <para>
    /// Dynamic Maps' <c>CorpseMarkerProvider</c> draws a corpse only if three things hold, and if
    /// any one fails it draws *nothing* — "Show Other Corpses In Raid" is off by default, so a
    /// misclassified companion is indistinguishable from a missing one:
    /// </para>
    /// <list type="number">
    /// <item>the player is still in <c>GameWorld.AllPlayersEverExisted</c>;</item>
    /// <item><c>Player.Corpse</c> is non-null (its <c>HasCorpse()</c>);</item>
    /// <item><c>player.GroupId == mainPlayer.GroupId</c>, non-empty (its
    /// <c>IsGroupedWithMainPlayer()</c>) — otherwise the body is categorised "Other Corpse".</item>
    /// </list>
    ///
    /// <para>
    /// Static analysis says all three should hold, so this logs the actual values instead of
    /// guessing again. It reproduces Dynamic Maps' checks rather than calling into it, so it
    /// reports the truth even if Dynamic Maps is absent or its internals move.
    /// </para>
    /// </summary>
    internal static class CompanionCorpseDiagnostics
    {
        private static FieldInfo? _corpseField;
        private static bool _corpseFieldResolved;

        public static void ReportOnDeath(BotOwner companion, string name)
        {
            if (!Tuning.LogCorpseMarkerChecks)
            {
                return;
            }

            try
            {
                Player? player = companion?.GetPlayer;
                if (player == null)
                {
                    Plugin.Log?.LogInfo($"[SoloSquadmate] [corpse-check] '{name}': no Player object; Dynamic Maps cannot mark it.");
                    return;
                }

                string companionGroup = player.Profile?.Info?.GroupId ?? "<null>";
                string bossGroup = CompanionSpawner.Boss?.Profile?.Info?.GroupId ?? "<null>";
                bool grouped = !string.IsNullOrEmpty(bossGroup) && companionGroup == bossGroup;

                bool hasCorpse = ReadCorpse(player) != null;

                bool everExisted;
                try
                {
                    everExisted = Singleton<GameWorld>.Instance?.AllPlayersEverExisted?
                        .Any(p => ReferenceEquals(p, player)) ?? false;
                }
                catch
                {
                    everExisted = false;
                }

                string verdict = grouped && hasCorpse && everExisted
                    ? "should draw as Friendly Corpse"
                    : "will NOT draw as a friendly body";

                Plugin.Log?.LogInfo(
                    $"[SoloSquadmate] [corpse-check] '{name}': groupId='{companionGroup}' "
                        + $"player='{bossGroup}' grouped={grouped}, hasCorpse={hasCorpse}, "
                        + $"inAllPlayersEverExisted={everExisted} — {verdict}.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[SoloSquadmate] [corpse-check] failed; diagnostic only, nothing else affected.");
                Plugin.Log?.LogWarning(ex.Message);
            }
        }

        /// <summary>
        /// Reads the same <c>Player.Corpse</c> field Dynamic Maps reflects on. Resolved once, and a
        /// missing field is itself the answer — that is exactly how this class of breakage looked in
        /// Amands's Graphics and AutoDeposit.
        /// </summary>
        private static object? ReadCorpse(Player player)
        {
            if (!_corpseFieldResolved)
            {
                _corpseFieldResolved = true;
                _corpseField = typeof(Player).GetField(
                    "Corpse",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                if (_corpseField == null)
                {
                    Plugin.Log?.LogWarning(
                        "[SoloSquadmate] [corpse-check] Player has no 'Corpse' field on this build — "
                            + "Dynamic Maps reflects the same name, so its corpse markers are broken too.");
                }
            }

            return _corpseField?.GetValue(player);
        }
    }
}
