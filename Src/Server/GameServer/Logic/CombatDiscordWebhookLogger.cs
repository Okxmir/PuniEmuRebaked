using System.Net;
using System.Text;
using System.Threading.Channels;
using Newtonsoft.Json;

namespace Puniemu.Src.Server.GameServer.Logic
{
    public sealed record CombatLogYoukai(long Id, string Name);

    public sealed record CombatLogEntry(
        string PlayerName,
        string FriendCode,
        long StageId,
        long StageNumber,
        IReadOnlyList<CombatLogYoukai> Team,
        DateTimeOffset StartedAt);

    /// <summary>
    /// Sends combat-start logs to Discord outside the HTTP request path.
    /// A Discord outage or rate limit must never slow down or break the game.
    /// </summary>
    public static class CombatDiscordWebhookLogger
    {
        private const int QueueCapacity = 20_000;
        private static readonly object InitLock = new();
        private static Channel<CombatLogEntry>? _queue;
        private static HttpClient? _httpClient;
        private static Uri? _webhookUri;
        private static Task? _worker;
        private static bool _initialized;
        private static long _droppedLogs;

        public static void Initialize(
            IConfiguration configuration,
            IHostApplicationLifetime lifetime)
        {
            lock (InitLock)
            {
                if (_initialized)
                    return;

                _initialized = true;
                bool enabled = configuration.GetValue("CombatLogs:Enabled", false);
                string? webhookUrl = configuration["CombatLogs:DiscordWebhookUrl"]?.Trim();

                if (!enabled)
                {
                    Console.WriteLine("[CombatLogs] Discord combat logs are disabled.");
                    return;
                }

                if (!Uri.TryCreate(webhookUrl, UriKind.Absolute, out Uri? webhookUri) ||
                    (webhookUri.Scheme != Uri.UriSchemeHttps &&
                     webhookUri.Scheme != Uri.UriSchemeHttp))
                {
                    Console.WriteLine(
                        "[CombatLogs] Enabled, but CombatLogs:DiscordWebhookUrl is missing or invalid.");
                    return;
                }

                _webhookUri = webhookUri;
                _httpClient = new HttpClient
                {
                    Timeout = TimeSpan.FromSeconds(10)
                };
                _queue = Channel.CreateBounded<CombatLogEntry>(
                    new BoundedChannelOptions(QueueCapacity)
                    {
                        SingleReader = true,
                        SingleWriter = false,
                        FullMode = BoundedChannelFullMode.DropWrite
                    });
                _worker = Task.Run(ProcessQueueAsync);

                lifetime.ApplicationStopping.Register(() =>
                {
                    _queue.Writer.TryComplete();
                    try
                    {
                        _worker?.Wait(TimeSpan.FromSeconds(3));
                    }
                    catch
                    {
                        // Server shutdown must continue even if Discord is unavailable.
                    }
                });

                Console.WriteLine("[CombatLogs] Discord combat logs are enabled.");
            }
        }

        public static void Enqueue(CombatLogEntry entry)
        {
            Channel<CombatLogEntry>? queue = _queue;
            if (queue == null)
                return;

            if (!queue.Writer.TryWrite(entry))
            {
                long dropped = Interlocked.Increment(ref _droppedLogs);
                if (dropped == 1 || dropped % 100 == 0)
                {
                    Console.WriteLine(
                        $"[CombatLogs] Discord queue is full; dropped logs: {dropped}.");
                }
            }
        }

        private static async Task ProcessQueueAsync()
        {
            Channel<CombatLogEntry> queue = _queue!;
            await foreach (CombatLogEntry entry in queue.Reader.ReadAllAsync())
            {
                try
                {
                    await SendWithRetryAsync(entry);
                }
                catch (Exception ex)
                {
                    Console.WriteLine(
                        $"[CombatLogs] Discord send failed: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        private static async Task SendWithRetryAsync(CombatLogEntry entry)
        {
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, _webhookUri);
                request.Content = new StringContent(
                    BuildPayload(entry),
                    Encoding.UTF8,
                    "application/json");

                using HttpResponseMessage response = await _httpClient!.SendAsync(request);
                if (response.IsSuccessStatusCode)
                    return;

                if (response.StatusCode == (HttpStatusCode)429)
                {
                    TimeSpan retryDelay = response.Headers.RetryAfter?.Delta ??
                        TimeSpan.FromSeconds(2);
                    if (retryDelay < TimeSpan.FromMilliseconds(250))
                        retryDelay = TimeSpan.FromMilliseconds(250);
                    if (retryDelay > TimeSpan.FromSeconds(30))
                        retryDelay = TimeSpan.FromSeconds(30);

                    await Task.Delay(retryDelay);
                    continue;
                }

                if ((int)response.StatusCode >= 500 && attempt < 3)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt));
                    continue;
                }

                Console.WriteLine(
                    $"[CombatLogs] Discord returned HTTP {(int)response.StatusCode}.");
                return;
            }
        }

        private static string BuildPayload(CombatLogEntry entry)
        {
            string team = string.Join(
                "\n",
                entry.Team.Select((youkai, index) =>
                    $"{index + 1}. {youkai.Name} (`{youkai.Id}`)"));

            var payload = new
            {
                username = "Puniemu Combat Logs",
                allowed_mentions = new { parse = Array.Empty<string>() },
                embeds = new[]
                {
                    new
                    {
                        color = 0x35A7FF,
                        fields = new object[]
                        {
                            new
                            {
                                name = "Joueur",
                                value = $"{entry.PlayerName}\nCode ami : `{entry.FriendCode}`",
                                inline = false
                            },
                            new
                            {
                                name = "Stage",
                                value = $"Niveau {entry.StageNumber}\nID : `{entry.StageId}`",
                                inline = false
                            },
                            new
                            {
                                name = "Équipe équipée",
                                value = team,
                                inline = false
                            },
                            new
                            {
                                name = "Heure",
                                value = $"<t:{entry.StartedAt.ToUnixTimeSeconds()}:F>",
                                inline = false
                            }
                        },
                        timestamp = entry.StartedAt.UtcDateTime.ToString("O")
                    }
                }
            };

            return JsonConvert.SerializeObject(payload);
        }
    }
}
