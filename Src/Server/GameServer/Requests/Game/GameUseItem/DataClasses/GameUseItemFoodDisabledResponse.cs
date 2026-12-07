using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Requests.GameUseItem.DataClasses;

public class GameUseItemFoodDisabledResponse : GameUseItemResponse
{
    public GameUseItemFoodDisabledResponse(YwpUserData userData, string itemData, long? itemId)
        : base(userData, itemData, itemId)
    {
        ResultType = 2;
        NextScreenType = 1;
        DialogMsg = "This Yo-kai does not accept food.";
        DialogTitle = "Food unavailable";
    }
}
