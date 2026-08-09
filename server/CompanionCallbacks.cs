using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Utils;

namespace soloSquadmate.Server;

[Injectable]
public class CompanionCallbacks(CompanionController companionController, HttpResponseUtil httpResponseUtil)
{
    /// <summary>
    /// Returns the bots unwrapped (NoBody) so the client can deserialize the payload
    /// straight into EFT's ProfileDescriptor, same as the stock bot generation route.
    /// </summary>
    public ValueTask<string> GenerateCompanions(string url, GenerateCompanionRequest info, MongoId sessionID)
    {
        var bots = companionController.GenerateCompanions(sessionID, info);
        return new ValueTask<string>(httpResponseUtil.NoBody(bots));
    }
}
