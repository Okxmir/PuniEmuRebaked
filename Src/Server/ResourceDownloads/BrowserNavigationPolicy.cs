using System.Net.Http.Headers;

namespace Puniemu.Src.Server.ResourceDownloads;

internal static class BrowserNavigationPolicy
{
    public const string VaryHeaders = "Sec-Fetch-Mode, Sec-Fetch-Dest, Accept, User-Agent";

    public static bool IsDirectNavigation(HttpRequest request)
    {
        string mode = request.Headers["Sec-Fetch-Mode"].ToString().Trim();
        string destination = request.Headers["Sec-Fetch-Dest"].ToString().Trim();
        if (mode.Equals("navigate", StringComparison.OrdinalIgnoreCase) ||
            destination.Equals("document", StringComparison.OrdinalIgnoreCase) ||
            destination.Equals("iframe", StringComparison.OrdinalIgnoreCase) ||
            destination.Equals("frame", StringComparison.OrdinalIgnoreCase))
            return true;

        // Native APK requests and browser subresources must keep downloading.
        // Older browsers lack Fetch Metadata but request an HTML document.
        if (mode.Length > 0 || destination.Length > 0) return false;
        string agent = request.Headers.UserAgent.ToString();
        if (!agent.StartsWith("Mozilla/", StringComparison.OrdinalIgnoreCase) &&
            !agent.StartsWith("Opera/", StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (string? header in request.Headers.Accept)
            foreach (string entry in (header ?? "").Split(','))
                if (MediaTypeWithQualityHeaderValue.TryParse(entry.Trim(), out var media) &&
                    (media.Quality ?? 1) > 0 &&
                    (string.Equals(media.MediaType, "text/html", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(media.MediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase)))
                    return true;
        return false;
    }
}
