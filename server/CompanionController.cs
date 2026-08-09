using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Constants;
using SPTarkov.Server.Core.Generators.Bot;

using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Bots;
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
    RandomUtil randomUtil)
{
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

            try
            {
                var bot = botGenerator.PrepareAndGenerateBot(sessionId, details);
                if (bot.Info is not null)
                {
                    // Only PMC levels are ours to set. A raider or a boss guard already carries
                    // the level its own generation tables chose, and overwriting it would
                    // misreport a bot whose gear was never derived from that number.
                    if (isPmc)
                    {
                        bot.Info.Level = level;
                    }

                    // The client expects PMC profiles to arrive with Side 'Savage',
                    // matching how the stock bot generation route hands them over.
                    if (bot.Info.Side is Sides.Bear or Sides.Usec)
                    {
                        bot.Info.Side = Sides.Savage;
                    }
                }

                results.Add(bot);
                logger.Info(
                    $"[SoloSquadmate:dev] Generated companion '{bot.Info?.Nickname}' role={requested} "
                        + $"level={bot.Info?.Level} difficulty={request.Difficulty}");
            }
            catch (Exception ex)
            {
                logger.Error($"[SoloSquadmate:dev] Failed to generate companion {i + 1}/{count}: {ex.Message}", ex);
            }
        }

        return results;
    }
}
