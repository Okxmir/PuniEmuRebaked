namespace Puniemu.Src.Server.GameServer.Logic
{
    /// <summary>
    /// Single temporary switch controlling public access to Walner Village.
    /// The map, stages and assets stay installed while access is disabled.
    /// </summary>
    public static class WalnerVillageAccess
    {
        public const bool IsEnabled = true;

        public const long MapId = 1016;
        public const long YoppleBossStageId = 1015028;

        public static bool IsWalnerVillageMap(long mapId) =>
            mapId == MapId;
    }
}
