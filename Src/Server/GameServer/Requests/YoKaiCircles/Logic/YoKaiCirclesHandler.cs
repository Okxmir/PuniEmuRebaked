using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using static Puniemu.Src.Server.GameServer.Requests.YoKaiCircles.Logic.YoKaiCirclesView;

namespace Puniemu.Src.Server.GameServer.Requests.YoKaiCircles.Logic
{
    /// <summary>
    /// Server-side Yo-kai Circles implementation hosted inside the WebView
    /// already opened by menu application 11. No client binary changes are
    /// required: ownership, completion and reward state all come from the save.
    /// </summary>
    public static class YoKaiCirclesHandler
    {
        private const string StateTableId = "ywp_user_yokai_circles";
        private static readonly TimeSpan RecentAccountLifetime =
            TimeSpan.FromMinutes(2);
        private static readonly TimeSpan AccountReferenceLifetime =
            TimeSpan.FromMinutes(15);

        private static readonly ConcurrentDictionary<string, SemaphoreSlim>
            AccountLocks = new(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, RecentAccount>
            RecentAccountsByClient = new(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, AccountReference>
            AccountReferences = new(StringComparer.Ordinal);

        private static readonly CircleDefinition[] Circles =
        [
            new(
                "usapyon_circle",
                "Usapyon Circle",
                2597000,
                "Usapyon",
                [
                    new(2152000, "Jibanyan", "top"),
                    new(2159010, "Komajiro", "right"),
                    new(2159000, "Komasan", "left"),
                ]),
            new(
                "showbonyan_circle",
                "Showbonyan Circle",
                2681000,
                "Showbonyan",
                [
                    new(2155000, "Robonyan", "top"),
                    new(2155010, "Goldenyan", "right"),
                    new(2578000, "Tomorrow Gal", "left"),
                ]),
            new(
                "unkeen_circle",
                "Unkeen Circle",
                2339000,
                "Unkeen",
                [
                    new(2335000, "Unfairy", "top"),
                    new(2337000, "Untidy", "right"),
                    new(2336000, "Unkaind", "bottom"),
                    new(2338000, "Unpleasant", "left"),
                ]),
            new(
                "usapyon_blaster_circle",
                "Usapyon Blaster Circle",
                2471000,
                "Usapyon Blaster",
                [
                    new(2455000, "Jibanyan Blaster", "top"),
                    new(2456010, "Komajiro Blaster", "right"),
                    new(2456000, "Komasan Blaster", "left"),
                ]),
            new(
                "letsbifrenz_circle",
                "Letsbifrenz Circle",
                2777000,
                "Letsbifrenz",
                [
                    new(2635000, "T-Wrecks", "top", 8),
                    new(2152090, "Nyanderthal", "right", 4),
                    new(2112000, "Reuknight", "bottom", 1),
                    new(2285000, "Mr. Sandmeh", "left", 5),
                ],
                "YoKaiCircles.letsbifrenz.png"),
        ];

        public static bool CanHandle(HttpContext ctx)
        {
            if (!HttpMethods.IsGet(ctx.Request.Method))
                return false;

            if (ctx.Request.Path.Equals(
                    "/yo-kai-circles",
                    StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!ctx.Request.Query.TryGetValue("webviewId", out var values))
                return false;

            return values.Any(value => value != null &&
                (value.Equals("KUROONI_KIYAKU2", StringComparison.OrdinalIgnoreCase)
                 || value.Equals("YOKAI_CIRCLES", StringComparison.OrdinalIgnoreCase)
                 || value.Equals("YO_KAI_CIRCLES", StringComparison.OrdinalIgnoreCase)));
        }

        public static async Task HandlePageAsync(HttpContext ctx)
        {
            var accountReference = ReadParameter(ctx.Request, "accountRef");
            var accountIdentifier = ReadFirstParameter(
                ctx.Request,
                "level5UserId",
                "gdkey",
                "userId",
                "characterId",
                "character_id");
            var gdkey = ResolveAccountReference(accountReference)
                ?? await ResolveGdkeyAsync(accountIdentifier)
                ?? ResolveRecentAccount(ctx);

            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            ctx.Response.Headers.Pragma = "no-cache";

            if (string.IsNullOrWhiteSpace(gdkey))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await ctx.Response.WriteAsync(BuildUnavailablePage());
                return;
            }

            var owned = await GetOwnedYoukaiIdsAsync(gdkey);
            var state = await LoadStateAsync(gdkey);
            accountReference = CreateAccountReference(gdkey);
            var circleIndex = ReadCircleIndex(ctx.Request);
            var showClaimAnimation =
                string.Equals(
                    ReadParameter(ctx.Request, "claimed"),
                    "1",
                    StringComparison.Ordinal)
                && state.ClaimedCircleIds.Contains(Circles[circleIndex].Id);
            await ctx.Response.WriteAsync(
                BuildPage(
                    accountReference,
                    owned,
                    state,
                    circleIndex,
                    showClaimAnimation));
        }

        /// <summary>
        /// Native application 11 calls this endpoint before opening its scene.
        /// An empty responseMessage means that the application is available;
        /// the client then opens the KUROONI_KIYAKU2 WebView, which is routed
        /// to <see cref="HandlePageAsync"/> above.
        /// </summary>
        public static async Task HandleStateCheckAsync(HttpContext ctx)
        {
            var gdkey = await ReadGdkeyFromNativeRequestAsync(ctx);
            if (!string.IsNullOrWhiteSpace(gdkey))
            {
                RecentAccountsByClient[GetClientKey(ctx)] = new RecentAccount(
                    gdkey,
                    DateTimeOffset.UtcNow + RecentAccountLifetime);
            }

            var response = new YoukaiMedalStateCheckResponse
            {
                ResultCode = 0,
                ResultType = 0,
                NextScreenType = 0,
                ResponseMessage = string.Empty,
            };

            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            await ctx.Response.WriteAsync(
                NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                    JsonConvert.SerializeObject(response)));
        }

        public static async Task HandleClaimAsync(HttpContext ctx)
        {
            var accountReference = ReadParameter(ctx.Request, "accountRef");
            var gdkey = ResolveAccountReference(accountReference);

            if (string.IsNullOrWhiteSpace(gdkey))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await ctx.Response.WriteAsync("Unknown account.");
                return;
            }

            var accountLock = AccountLocks.GetOrAdd(
                gdkey,
                static _ => new SemaphoreSlim(1, 1));
            await accountLock.WaitAsync();

            var rewardClaimed = false;
            try
            {
                var circleIndex = ReadCircleIndex(ctx.Request);
                var circle = Circles[circleIndex];
                var owned = await GetOwnedYoukaiIdsAsync(gdkey);
                var complete = circle.Members.All(
                    member => owned.Contains(member.Id));
                var state = await LoadStateAsync(gdkey);

                if (complete && !state.ClaimedCircleIds.Contains(circle.Id))
                {
                    var youkaiTable = new TableParser<YwpUserYoukai>(
                        await Puniemu.Src.UserDataManager.Logic.UserDataManager
                            .GetYwpUserAsync<string>(gdkey, "ywp_user_youkai") ?? "");
                    var skillTable = new TableParser<YwpUserYoukaiSkill>(
                        await Puniemu.Src.UserDataManager.Logic.UserDataManager
                            .GetYwpUserAsync<string>(gdkey, "ywp_user_youkai_skill") ?? "");
                    var bonusTable = new TableParser<YwpUserYoukaiBonusEffect>(
                        await Puniemu.Src.UserDataManager.Logic.UserDataManager
                            .GetYwpUserAsync<string>(gdkey, "ywp_user_youkai_bonus_effect") ?? "");
                    var dictionaryTable = new TableParser<YwpUserDictionary>(
                        await Puniemu.Src.UserDataManager.Logic.UserDataManager
                            .GetYwpUserAsync<string>(gdkey, "ywp_user_dictionary") ?? "");

                    await YoukaiManager.AddYoukai(
                        youkaiTable,
                        circle.RewardYoukaiId,
                        skillTable,
                        bonusTable,
                        gdkey);
                    DictionaryManager.EditDictionary(
                        ref dictionaryTable,
                        circle.RewardYoukaiId,
                        addSeen: true,
                        addBefriends: true);
                    state.ClaimedCircleIds.Add(circle.Id);

                    await Puniemu.Src.UserDataManager.Logic.UserDataManager
                        .SetYwpUserAsync(gdkey, "ywp_user_youkai", youkaiTable.ToString());
                    await Puniemu.Src.UserDataManager.Logic.UserDataManager
                        .SetYwpUserAsync(gdkey, "ywp_user_youkai_skill", skillTable.ToString());
                    await Puniemu.Src.UserDataManager.Logic.UserDataManager
                        .SetYwpUserAsync(gdkey, "ywp_user_youkai_bonus_effect", bonusTable.ToString());
                    await Puniemu.Src.UserDataManager.Logic.UserDataManager
                        .SetYwpUserAsync(gdkey, "ywp_user_dictionary", dictionaryTable.ToString());
                    await Puniemu.Src.UserDataManager.Logic.UserDataManager
                        .SetYwpUserAsync(gdkey, StateTableId, state);
                    await Puniemu.Src.UserDataManager.Logic.UserDataManager
                        .FlushAccountNowAsync(gdkey);
                    rewardClaimed = true;
                }
            }
            finally
            {
                accountLock.Release();
            }

            ctx.Response.Redirect(
                "/yo-kai-circles?accountRef="
                + Uri.EscapeDataString(accountReference)
                + "&circle="
                + ReadCircleIndex(ctx.Request)
                + (rewardClaimed ? "&claimed=1" : string.Empty),
                permanent: false);
        }

        private static int ReadCircleIndex(HttpRequest request)
        {
            var rawValue = ReadParameter(request, "circle");
            return int.TryParse(rawValue, out var value)
                ? Math.Clamp(value, 0, Circles.Length - 1)
                : 0;
        }

        private static async Task<HashSet<long>> GetOwnedYoukaiIdsAsync(
            string gdkey)
        {
            var parser = new TableParser<YwpUserYoukai>(
                await Puniemu.Src.UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<string>(gdkey, "ywp_user_youkai") ?? "");
            return parser.Items.Select(youkai => youkai.YoukaiId).ToHashSet();
        }

        private static async Task<YoKaiCircleState> LoadStateAsync(string gdkey)
        {
            var state = await Puniemu.Src.UserDataManager.Logic.UserDataManager
                .GetYwpUserAsync<YoKaiCircleState>(gdkey, StateTableId);
            state ??= new YoKaiCircleState();
            state.ClaimedCircleIds ??= [];
            return state;
        }

        private static string ReadParameter(HttpRequest request, string name)
        {
            var value = request.Query[name].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();

            if (request.HasFormContentType)
            {
                var form = request.ReadFormAsync().GetAwaiter().GetResult();
                value = form[name].FirstOrDefault();
            }

            return value?.Trim() ?? string.Empty;
        }

        private static string ReadFirstParameter(
            HttpRequest request,
            params string[] names)
        {
            foreach (var name in names)
            {
                var value = ReadParameter(request, name);
                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }

            return string.Empty;
        }

        private static async Task<string?> ResolveGdkeyAsync(string identifier)
        {
            if (string.IsNullOrWhiteSpace(identifier))
                return null;

            // Most native requests call the gdkey "level5UserId". Older
            // WebViews instead send the public userId in a parameter named
            // userId, so accept both representations.
            var account = await Puniemu.Src.UserDataManager.Logic.UserDataManager
                .GetAccountFromGdkeyAsync(identifier);
            if (!string.IsNullOrWhiteSpace(account?.Gdkey))
                return account.Gdkey;

            var gdkey = await Puniemu.Src.UserDataManager.Logic.UserDataManager
                .GetGdkeyFromUserId(identifier);
            if (!string.IsNullOrWhiteSpace(gdkey))
                return gdkey;

            gdkey = await Puniemu.Src.UserDataManager.Logic.UserDataManager
                .GetGdkeyFromCharacterId(identifier);
            if (!string.IsNullOrWhiteSpace(gdkey))
                return gdkey;

            // A few client builds Base64-encode the WebView userId.
            try
            {
                var decoded = Encoding.UTF8.GetString(
                    Convert.FromBase64String(identifier));
                if (!string.Equals(decoded, identifier, StringComparison.Ordinal))
                {
                    return await ResolveGdkeyAsync(decoded);
                }
            }
            catch (FormatException)
            {
                // Plain userId: nothing else to decode.
            }

            return null;
        }

        private static async Task<string?> ReadGdkeyFromNativeRequestAsync(
            HttpContext ctx)
        {
            try
            {
                var readResult = await ctx.Request.BodyReader.ReadAsync();
                var encryptedRequest = Encoding.UTF8.GetString(
                    readResult.Buffer.ToArray());
                ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);

                var json = NHNCrypt.Logic.NHNCrypt.DecryptRequest(
                    encryptedRequest);
                if (string.IsNullOrWhiteSpace(json))
                    return null;

                var request = JObject.Parse(json);
                foreach (var propertyName in new[]
                {
                    "level5UserId",
                    "gdkey",
                    "gdkeyValue",
                    "userId",
                    "characterId",
                })
                {
                    var identifier = request.GetValue(
                        propertyName,
                        StringComparison.OrdinalIgnoreCase)?.ToString();
                    var gdkey = await ResolveGdkeyAsync(identifier ?? string.Empty);
                    if (!string.IsNullOrWhiteSpace(gdkey))
                        return gdkey;
                }
            }
            catch (Exception exception)
            {
                Console.WriteLine(
                    $"[YoKaiCircles] Could not identify native request: {exception.Message}");
            }

            return null;
        }

        private static string GetClientKey(HttpContext ctx)
        {
            var forwardedAddress = ctx.Request.Headers["X-Forwarded-For"]
                .FirstOrDefault()?
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?
                .Trim();
            var address = forwardedAddress
                ?? ctx.Connection.RemoteIpAddress?.ToString()
                ?? "unknown";
            return address;
        }

        private static string? ResolveRecentAccount(HttpContext ctx)
        {
            var key = GetClientKey(ctx);
            if (!RecentAccountsByClient.TryGetValue(key, out var recent))
                return null;

            if (recent.ExpiresAt > DateTimeOffset.UtcNow)
                return recent.Gdkey;

            RecentAccountsByClient.TryRemove(key, out _);
            return null;
        }

        private static string CreateAccountReference(string gdkey)
        {
            var reference = Guid.NewGuid().ToString("N");
            AccountReferences[reference] = new AccountReference(
                gdkey,
                DateTimeOffset.UtcNow + AccountReferenceLifetime);
            return reference;
        }

        private static string? ResolveAccountReference(string reference)
        {
            if (string.IsNullOrWhiteSpace(reference)
                || !AccountReferences.TryGetValue(reference, out var account))
            {
                return null;
            }

            if (account.ExpiresAt > DateTimeOffset.UtcNow)
                return account.Gdkey;

            AccountReferences.TryRemove(reference, out _);
            return null;
        }

        private static string BuildPage(string accountReference, HashSet<long> owned,
            YoKaiCircleState state, int circleIndex, bool showClaimAnimation) =>
            YoKaiCirclesView.Render(Circles, accountReference, owned,
                state.ClaimedCircleIds, circleIndex, showClaimAnimation);

        private static string BuildUnavailablePage() => """
            <!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1">
            <style>body{margin:0;padding:35px 20px;background:#5ec8ee;font-family:Arial,sans-serif;color:#17466a;text-align:center}.box{padding:22px;border:3px solid white;border-radius:18px;background:#eefbff}</style>
            </head><body><div class="box"><h2>Yo-kai Circles</h2><p>Your player profile could not be loaded. Please close and reopen this application.</p></div></body></html>
            """;

        private static string Html(string value) =>
            System.Net.WebUtility.HtmlEncode(value);

        private sealed record RecentAccount(string Gdkey, DateTimeOffset ExpiresAt);
        private sealed record AccountReference(string Gdkey, DateTimeOffset ExpiresAt);

        private sealed class YoKaiCircleState
        {
            [JsonProperty("claimedCircleIds")]
            public HashSet<string> ClaimedCircleIds { get; set; } =
                new(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class YoukaiMedalStateCheckResponse : CommonResponse
        {
            [JsonProperty("responseMessage")]
            public string ResponseMessage { get; set; } = string.Empty;
        }
    }
}
