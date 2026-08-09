using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Utils;

namespace soloSquadmate.Server;

[Injectable(TypePriority = OnLoadOrder.Routers)]
public class CompanionStaticRouter(JsonUtil jsonUtil, CompanionCallbacks companionCallbacks)
    : StaticRouter(
        jsonUtil,
        [
            new RouteAction<GenerateCompanionRequest>(
                "/singleplayer/solosquadmate-dev/generateCompanions",
                async (url, info, sessionID, output, cancellationToken) =>
                    await companionCallbacks.GenerateCompanions(url, info, sessionID)
            ),
        ]
    ) { }
