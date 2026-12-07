namespace Puniemu.Src.Server.GameServer.Logic
{
    /// <summary>
    /// Single switch controlling public access to the Mystery Way event.
    /// Event data stays installed while disabled, so it can be restored later.
    /// </summary>
    public static class MysteryWayAccess
    {
        public static readonly bool IsEnabled = false;

        // The shared map button must remain visible while any supported
        // public event uses it, even when Mystery Way itself is closed.
        public static int EventButtonHiddenFlag =>
            IsEnabled || TerrorEventData.IsEnabled || Scramble.ScrambleRuntimeFeature.IsButtonVisible(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ? 0 : 1;

        public static bool IsMysteryWayMap(long mapId) =>
            mapId is 4001 or 4002 or 4003;
    }
}
