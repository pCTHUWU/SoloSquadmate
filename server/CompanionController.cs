using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Constants;
using SPTarkov.Server.Core.Generators.Bot;

using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Bots;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace soloSquadmate.Server;

public record GenerateCompanionRequest : IRequestData
{
    public string Side { get; set; } = Sides.Usec;
    public string Difficulty { get; set; } = "normal";
    public int Count { get; set; } = 1;

    /// <summary>
    /// One WildSpawnType name per companion, chosen client-side. Absent or short lists fall back
    /// to a PMC of the requested side, which is what older clients send.
    /// </summary>
    public List<string>? Roles { get; set; }
}

[Injectable]
public class CompanionController(
    ISptLogger<CompanionController> logger,
    BotGenerator botGenerator,
    GlobalTable globalTable,
    RandomUtil randomUtil)
{
    /// <summary>
    /// The experience total that puts a bot exactly at <paramref name="level"/>.
    ///
    /// Setting <c>Info.Level</c> alone does nothing on the client. <c>EFT.ProfileInfo.Level</c> is
    /// a computed, get-only property - <c>Level => GetLevel(Experience)</c> - so the client throws
    /// the server's Level away and derives its own from Experience. SPT's own
    /// <c>BotLevelGenerator.GenerateBotLevel</c> hard-returns <c>Exp = 0, Level = 1</c> for
    /// anything that is not a PMC, so every non-PMC ally arrived in raid displaying as level 1
    /// while the server log cheerfully reported the level it had just assigned.
    ///
    /// The client's <c>GetLevel</c> walks the same table accumulating until the total exceeds the
    /// experience given, so the sum of the first <c>level</c> entries lands exactly on
    /// <c>level</c> - which is also how SPT derives a PMC's experience.
    /// </summary>
    private int GetExperienceForLevel(int level)
    {
        var table = globalTable.Configuration.Exp.Level.ExperienceTable;
        var capped = Math.Clamp(level, 1, table.Length);

        var experience = 0;
        for (var i = 0; i < capped; i++)
        {
            experience += table[i].Experience;
        }

        return experience;
    }

    /// <summary>
    /// SPT derives PMC gear quality from the bot's level, not from AI difficulty, so
    /// difficulty is mapped onto a level band here. Levels come straight from the game's
    /// own weighted gear tables for that band, keeping loadouts varied and balanced
    /// instead of hand-picking items.
    /// </summary>
    private int GetLevelForDifficulty(string? difficulty)
    {
        return difficulty?.ToLowerInvariant() switch
        {
            "easy" => randomUtil.RandInt(1, 15),
            "normal" => randomUtil.RandInt(15, 30),
            "hard" => randomUtil.RandInt(30, 50),
            "impossible" => randomUtil.RandInt(50, 79),
            _ => randomUtil.RandInt(15, 30),
        };
    }

    /// <summary>
    /// The gear tier Acid's Progressive Bot System gave this companion, or "none" when APBS is
    /// absent or skipped the bot.
    ///
    /// Worth logging because APBS is invisible from here otherwise. It replaces SPT's bot level
    /// generator with a cancelling prefix, derives a tier from the level it picks, and generates
    /// the bot's gear from that tier - but its own equipment log is written from the route handler
    /// for /client/game/bot/generate, so a companion generated on our route never appears in it.
    ///
    /// What to look for: APBS reads the tier from <c>PlayerLevel</c>, which we only set for PMCs,
    /// so a non-PMC ally reporting tier 1 means it was geared as though the player were level 1 -
    /// the worst tables - regardless of the level shown next to it.
    /// </summary>
    private static string DescribeApbsTier(BotBase bot)
    {
        var extensionData = bot.Info?.ExtensionData;
        if (extensionData is null || !extensionData.TryGetValue("Tier", out var tier))
        {
            return "none";
        }

        return tier?.ToString() ?? "none";
    }

    public List<BotBase> GenerateCompanions(MongoId sessionId, GenerateCompanionRequest request)
    {
        var side = string.Equals(request.Side, Sides.Bear, StringComparison.OrdinalIgnoreCase)
            ? Sides.Bear
            : Sides.Usec;
        var role = side == Sides.Bear ? Sides.PmcBear : Sides.PmcUsec;
        var count = Math.Clamp(request.Count, 1, 4);

        var results = new List<BotBase>();
        for (var i = 0; i < count; i++)
        {
            // Per-companion role, falling back to the PMC role for the requested side.
            var requested = request.Roles is not null && i < request.Roles.Count && !string.IsNullOrWhiteSpace(request.Roles[i])
                ? request.Roles[i]
                : role;

            var isPmc = string.Equals(requested, Sides.PmcBear, StringComparison.OrdinalIgnoreCase)
                || string.Equals(requested, Sides.PmcUsec, StringComparison.OrdinalIgnoreCase);

            var level = GetLevelForDifficulty(request.Difficulty);

            // PlayerLevel is what the level range is derived from, so pointing it at the
            // desired level with zero deltas pins the bot to exactly that level without
            // touching any shared/global config.
            //
            // Only PMCs get that treatment. Scavs, raiders, rogues and boss guards take their
            // loadout from role-specific tables rather than a level band, so pinning a level for
            // them would fight the generator instead of steering it.
            var details = new BotGenerationDetails
            {
                IsPmc = isPmc,
                Role = requested,
                RoleLowercase = requested.ToLowerInvariant(),
                Side = isPmc ? side : Sides.Savage,
                BotCountToGenerate = 1,
                BotDifficulty = request.Difficulty,
                IsPlayerScav = false,
                AllPmcsHaveSameNameAsPlayer = false,
            };

            if (isPmc)
            {
                details.BotLevel = level;
                details.PlayerLevel = level;
                details.BotRelativeLevelDeltaMin = 0;
                details.BotRelativeLevelDeltaMax = 0;
            }

            // Pins the level for every role, which the zero deltas above no longer do on their own.
            //
            // Acid's Progressive Bot System replaces SPT's level generator with a cancelling prefix
            // that ignores BotRelativeLevelDelta entirely and derives the bot's *gear tier* from
            // PlayerLevel instead. Since PlayerLevel is only set for PMCs above, every non-PMC ally
            // was being geared as though the player were level 1: confirmed 2026-08-12, where a
            // level-67 bossKnight, a level-76 Gluhar guard and a level-60 marksman all reported
            // apbsTier=1 while the one PMC reported apbsTier=6. Bosses still carry their signature
            // items, so this is easy to miss by eye - it is the weapon, ammo and plates that come
            // from the worst tables.
            //
            // Both generators honour this override identically and it beats the template's own
            // range, so min == max == level pins the level exactly under either. Harmless without
            // APBS: vanilla returns early for non-PMCs, and for PMCs it agrees with the deltas.
            details.LocationSpecificPmcLevelOverride = new MinMax<int>(level, level);

            try
            {
                var bot = botGenerator.PrepareAndGenerateBot(sessionId, details);
                if (bot.Info is not null)
                {
                    // Gear is already generated by this point, so setting the displayed level
                    // afterwards cannot skew a non-PMC's loadout - it only stops guards and
                    // raiders arriving as level 1, which is what the generator leaves in
                    // base.json when no level band was requested.
                    //
                    // Experience is the one that actually carries: the client ignores Level and
                    // recomputes it from Experience. Level is still set so the two agree, and so
                    // anything server-side reading it sees the same number.
                    bot.Info.Level = level;
                    bot.Info.Experience = GetExperienceForLevel(level);

                    // The client expects PMC profiles to arrive with Side 'Savage',
                    // matching how the stock bot generation route hands them over.
                    if (bot.Info.Side is Sides.Bear or Sides.Usec)
                    {
                        bot.Info.Side = Sides.Savage;
                    }
                }

                results.Add(bot);
                // Experience is logged alongside the level because the level here is just the
                // value assigned a few lines up - it can never disagree, so on its own it proved
                // nothing. Experience is what the client actually reads; an exp of 0 against a
                // non-zero level is the signature of the level-1 bug returning.
                logger.Info(
                    $"[SoloSquadmate] Generated companion '{bot.Info?.Nickname}' role={requested} "
                        + $"level={bot.Info?.Level} exp={bot.Info?.Experience} "
                        + $"apbsTier={DescribeApbsTier(bot)} difficulty={request.Difficulty}");
            }
            catch (Exception ex)
            {
                logger.Error($"[SoloSquadmate] Failed to generate companion {i + 1}/{count}: {ex.Message}", ex);
            }
        }

        return results;
    }
}
