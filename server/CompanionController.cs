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
            var level = GetLevelForDifficulty(request.Difficulty);

            // PlayerLevel is what the level range is derived from, so pointing it at the
            // desired level with zero deltas pins the bot to exactly that level without
            // touching any shared/global config.
            var details = new BotGenerationDetails
            {
                IsPmc = true,
                Role = role,
                RoleLowercase = role.ToLowerInvariant(),
                Side = side,
                BotLevel = level,
                PlayerLevel = level,
                BotRelativeLevelDeltaMin = 0,
                BotRelativeLevelDeltaMax = 0,
                BotCountToGenerate = 1,
                BotDifficulty = request.Difficulty,
                IsPlayerScav = false,
                AllPmcsHaveSameNameAsPlayer = false,
            };

            try
            {
                var bot = botGenerator.PrepareAndGenerateBot(sessionId, details);
                if (bot.Info is not null)
                {
                    bot.Info.Level = level;

                    // The client expects PMC profiles to arrive with Side 'Savage',
                    // matching how the stock bot generation route hands them over.
                    if (bot.Info.Side is Sides.Bear or Sides.Usec)
                    {
                        bot.Info.Side = Sides.Savage;
                    }
                }

                results.Add(bot);
                logger.Info($"[SoloSquadmate:dev] Generated companion '{bot.Info?.Nickname}' role={role} level={level} difficulty={request.Difficulty}");
            }
            catch (Exception ex)
            {
                logger.Error($"[SoloSquadmate:dev] Failed to generate companion {i + 1}/{count}: {ex.Message}", ex);
            }
        }

        return results;
    }
}
