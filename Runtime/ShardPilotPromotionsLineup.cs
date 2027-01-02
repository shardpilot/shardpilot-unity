using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ShardPilot
{
    internal static class ShardPilotPromotionsLineupWire
    {
        private const int MaximumBodyBytes = 65536;
        private const string LocalTime = "yyyy-MM-dd'T'HH:mm:ss";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex Bearer = new Regex(@"\Asp_[\x21-\x7e]+\z");
        private static readonly Regex StrongTag = new Regex("\\A\"g[0-9]+-[a-f0-9]{64}\"\\z");
        private static readonly Regex Key = new Regex(@"\A(?:[\uD800-\uDBFF][\uDC00-\uDFFF]|[^\u0000-\u001F\u007F-\u009F\uD800-\uDFFF]){1,128}\z");
        private static readonly Regex Digest = new Regex(@"\A[a-f0-9]{64}\z");
        private static readonly Regex CreativeId = new Regex(@"\Asmver_[a-f0-9]{8}-[a-f0-9]{4}-7[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}\z");
        private static readonly HashSet<string> Countries = new HashSet<string>((
            "AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ " +
            "CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR " +
            "GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT JE JM JO JP " +
            "KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK ML MM MN MO MP MQ MR MS MT MU MV MW MX MY MZ " +
            "NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY QA RE RO RS RU RW " +
            "SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ TC TD TF TG TH TJ TK TL TM TN TO TR TT TV TW TZ " +
            "UA UG UM US UY UZ VA VC VE VG VI VN VU WF WS YE YT ZA ZM ZW").Split(' '), StringComparer.Ordinal);

        internal static bool IsBearer(string value) => value != null && Bearer.IsMatch(value);
        internal static bool IsStore(string value) => value == "app_store" || value == "google_play";
        internal static bool IsKey(object value) => value is string text && text.Length <= 256 &&
            !string.IsNullOrWhiteSpace(text) && Key.IsMatch(text);

        internal static bool IsDigest(string value) => value != null && Digest.IsMatch(value);
        internal static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        internal static bool MatchesTag(string body, string tag) => tag != null && StrongTag.IsMatch(tag) &&
            tag.EndsWith("-" + Hash(Utf8.GetBytes(body)) + "\"", StringComparison.Ordinal);
        private static bool ReadObject(string body, out Dictionary<string, object> fields)
        {
            fields = null;
            if (string.IsNullOrEmpty(body) || body.Length > MaximumBodyBytes) return false;
            try
            {
                return Utf8.GetByteCount(body) <= MaximumBodyBytes &&
                    ShardPilotJsonParser.TryParseUniqueObject(body, out fields, out _);
            }
            catch (EncoderFallbackException) { return false; }
        }
        internal static bool IsError(string body, string expected) =>
            ReadObject(body, out var fields) && fields.Count == 1 &&
            fields.TryGetValue("code", out var code) && (code as string) == expected;

        internal static bool IsLineup(string body, string store) => TryLineup(body, store, out _);

        internal static bool TryLineup(string body, string store, out Dictionary<string, object> map)
        {
            map = null;
            if (!ReadObject(body, out var fields) || !Shape(fields,
                "schema_version lineup_version store compiled_at max_age_seconds offline_limit_seconds host_minimum_age delivery_bases delivery resume_at placements", out map)) return false;
            if (!Number(map["schema_version"], 1, 1) || (map["store"] as string) != store ||
                !Number(map["max_age_seconds"], 300, 300) || !Number(map["host_minimum_age"], 0, 18) ||
                !Number(map["offline_limit_seconds"], 3600, 86400) || (long)map["offline_limit_seconds"] % 3600 != 0) return false;
            var mode = map["delivery"] as string;
            if (mode == "ready")
                return Number(map["lineup_version"], 1, 9007199254740991) && Timestamp(map["compiled_at"], true) &&
                    map["resume_at"] == null && Array(map["delivery_bases"], 1, 8, Base, x => (string)x) &&
                    Array(map["placements"], 0, 20, p => Placement(p, store), x => Field(x, "placement_key"));
            return Number(map["lineup_version"], 0, 0) && map["compiled_at"] == null &&
                map["delivery_bases"] is List<object> bases && bases.Count == 0 &&
                map["placements"] is List<object> placements && placements.Count == 0 &&
                (mode == "off" ? map["resume_at"] == null : mode == "holdout" && Timestamp(map["resume_at"], true));
        }
        private static bool Placement(object value, string store) => Shape(value, "placement_key kind caps entries", out var map) &&
            IsKey(map["placement_key"]) && OneOf(map["kind"], "shelf", "native", "interstitial") &&
            Shape(map["caps"], "per_session per_day minimum_gap_minutes skip_first_session", out var caps) &&
            OptionalNumber(caps["per_session"], 1, int.MaxValue) && OptionalNumber(caps["per_day"], 1, int.MaxValue) &&
            Number(caps["minimum_gap_minutes"], 0, 1440) && caps["skip_first_session"] is bool &&
            Array(map["entries"], 0, 16, e => Entry(e, store == "google_play" && (string)map["kind"] == "shelf"), x => Field(x, "promotion_key")) && ((List<object>)map["entries"]).Cast<Dictionary<string, object>>()
                .Where(entry => (string)entry["tier"] == "campaign").Select(entry => entry["share_percent"]).Distinct().Count() <= 1;
        private static bool Entry(object value, bool allowLink) => Shape(value,
            "promotion_key promoted_game_key store_id tier share_percent weight window caps countries minimum_age default_language texts variants", out var map) &&
            (!map.TryGetValue("link", out var link) || allowLink && Shape(link, "code", out var code) &&
                code["code"] is string token && Regex.IsMatch(token, @"\A[A-Za-z0-9_-]{21}[AQgw]\z")) &&
            (!map.TryGetValue("demo", out var demo) || Shape(demo, "url", out var fields) &&
                fields["url"] is string url && url.Length <= 128 &&
                Regex.IsMatch(url, @"\Ahttps://[^/?#@\\\s]+/[23456789abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ]{16}\z") &&
                Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsWellFormedOriginalString()) &&
            IsKey(map["promotion_key"]) && IsKey(map["promoted_game_key"]) && Text(map["store_id"], 255) &&
            OneOf(map["tier"], "campaign", "normal", "filler") && OptionalNumber(map["share_percent"], 0, 100) &&
            Number(map["weight"], 1, 10) && Window(map["window"]) &&
            Shape(map["caps"], "per_day lifetime rest_after_click_days", out var caps) &&
            OptionalNumber(caps["per_day"], 1, int.MaxValue) && OptionalNumber(caps["lifetime"], 1, int.MaxValue) &&
            Number(caps["rest_after_click_days"], 0, 365) &&
            ((map["countries"] as string) == "*" || Array(map["countries"], 1, 249, x => x is string country && Countries.Contains(country), x => (string)x)) &&
            Number(map["minimum_age"], 0, 18) && Language(map["default_language"]) &&
            Array(map["texts"], 1, 16, Card, x => Field(x, "language").ToLowerInvariant()) &&
            Array(map["variants"], 1, 48, Variant, x => Field(x, "kind") + ":" + Field(x, "language").ToLowerInvariant() + ":" + Field(x, "orientation"));
        private static bool Card(object value) => Shape(value, "language title line", out var map) &&
            Language(map["language"]) && Text(map["title"], 128) && Text(map["line"], 256);
        private static bool Variant(object value) => Shape(value,
            "creative_version_id kind language orientation renditions", out var map) &&
            CreativeId.IsMatch(map["creative_version_id"] as string ?? "") && Language(map["language"]) &&
            ((map["kind"] as string) == "icon" ? (map["orientation"] as string) == "any" :
                (map["kind"] as string) == "image" && OneOf(map["orientation"], "portrait", "landscape")) &&
            Array(map["renditions"], 1, 8, Rendition);
        private static bool Rendition(object value) => Shape(value, "width_px height_px bytes content_type sha256", out var map) &&
            Number(map["width_px"], 1, 16384) && Number(map["height_px"], 1, 16384) &&
            Number(map["bytes"], 1, 2097152) && OneOf(map["content_type"], "image/png", "image/jpeg") &&
            Digest.IsMatch(map["sha256"] as string ?? "");

        private static bool Window(object value)
        {
            if (!Shape(value, "basis start end", out var map) || !OneOf(map["basis"], "utc", "local")) return false;
            var utc = (string)map["basis"] == "utc";
            var start = map["start"];
            var end = map["end"];
            return (start == null || Timestamp(start, utc)) && (end == null || Timestamp(end, utc)) &&
                (start == null || end == null || string.CompareOrdinal((string)start, (string)end) < 0);
        }

        private static bool Base(object value) => value is string text && Text(text, 512) &&
            text.StartsWith("https://", StringComparison.Ordinal) && text.EndsWith("/", StringComparison.Ordinal) &&
            Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.IsWellFormedOriginalString() &&
            uri.Host.Length != 0 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
        private static bool Language(object value) => value is string text && text.Length > 1 && text[1] != '-' &&
            ShardPilotConsentNoticeValidator.IsLocale(text);
        private static bool Timestamp(object value, bool utc) => value is string text &&
            DateTime.TryParseExact(text, utc ? LocalTime + "'Z'" : LocalTime,
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        private static bool Number(object value, long min, long max) => value is long number && number >= min && number <= max;
        private static bool OptionalNumber(object value, long min, long max) => value == null || Number(value, min, max);
        private static bool OneOf(object value, params string[] values) => value is string text && System.Array.IndexOf(values, text) >= 0;
        private static string Field(object value, string key) => (string)((Dictionary<string, object>)value)[key];

        private static bool Text(object value, int maximum)
        {
            if (!(value is string text) || text.Length == 0 || text.Length > 2 * maximum) return false;
            var length = 0;
            foreach (var ch in text) if (!char.IsLowSurrogate(ch)) length++;
            return length <= maximum;
        }

        private static bool Shape(object value, string keys, out Dictionary<string, object> map)
        {
            map = value as Dictionary<string, object>;
            var required = keys.Split(' ');
            if (map == null) return false;
            foreach (var key in required) if (!map.ContainsKey(key)) return false;
            return true;
        }
        private static bool Array(object value, int min, int max, Func<object, bool> item, Func<object, string> key = null)
        {
            if (!(value is List<object> list) || list.Count < min || list.Count > max) return false;
            var seen = key == null ? null : new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in list)
                if (!item(element) || (seen != null && !seen.Add(key(element)))) return false;
            return true;
        }
    }

    // Implementations preserve the encoded target and omit all ambient cookies.
    internal interface IShardPilotPromotionsLineupSender : IShardPilotHttpRequestSender { }

    internal sealed class ShardPilotPromotionsLineupResult
    {
        internal readonly string Body, ETag, Error;
        internal readonly int RetryAfterSeconds;

        internal ShardPilotPromotionsLineupResult(string body = null, string tag = null, string error = null, int retryAfter = 0)
        {
            (Body, ETag, Error, RetryAfterSeconds) = (body, tag, error, retryAfter);
        }
    }

    internal sealed class ShardPilotPromotionsLineup
    {
        private readonly ShardPilotConfig _config;
        private readonly IShardPilotPromotionsLineupSender _sender;
        private readonly ShardPilotDispatcher _callbackHost = ShardPilotDispatcher.CapturedHost;
        private readonly Func<bool> _hostCurrent;
        private readonly Func<DateTimeOffset> _clock;
        private readonly ShardPilotPromotionsCache _cache;
        private readonly ShardPilotPromotionsMedia _media;
        private readonly object _gate = new object();
        private (string Origin, string Workspace, string App, string Environment, string Store, string Bearer) _scope;
        private string _scopeKey;
        private ShardPilotPromotionsSnapshot _current, _shelfRefresh;
        private long _generation, _sequence, _settled;

        internal ShardPilotPromotionsLineup(ShardPilotConfig config, IShardPilotPromotionsLineupSender sender,
            Func<bool> hostCurrent = null, ShardPilotPromotionsCache cache = null,
            Func<DateTimeOffset> clock = null, ShardPilotPromotionsMedia media = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _sender = sender ?? throw new ArgumentNullException(nameof(sender));
            _hostCurrent = hostCurrent ?? (() => true);
            (_cache, _clock, _media) = (cache, clock ?? (() => ShardPilotWaitClock.UtcNow), media);
        }

        private (string Origin, string Workspace, string App, string Environment, string Store, string Bearer) Scope(string store) =>
            (_config.AppUrl, _config.WorkspaceKey, _config.AppKey, _config.EnvironmentKey, store, _config.PublishableKey);
        private void Reset()
        {
            if (_scopeKey != null) _cache.Clear();
            _generation++;
            _shelfRefresh = null;
            _scope = default;
            _scopeKey = null;
            _current = null;
        }

        private void SelectScope((string Origin, string Workspace, string App, string Environment, string Store, string Bearer) scope)
        {
            if (_scope == scope) return;
            Reset();
            _scope = scope;
            if (_cache == null) return;
            _scopeKey = ShardPilotPromotionsCache.ScopeKey(scope.Origin.TrimEnd('/'), scope.Workspace,
                scope.App, scope.Environment, scope.Store, scope.Bearer);
            _current = _cache.Load(_scopeKey, scope.Store);
        }

        internal ShardPilotPromotionsLineupResult Cached(string store, bool offline) => CachedSnapshot(store, offline)?.Result;

        internal string CounterScope => ShardPilotPromotionsCache.ScopeKey(_config.AppUrl?.TrimEnd('/'),
            _config.WorkspaceKey, _config.AppKey, _config.EnvironmentKey);

        internal bool KeepShelfOpen(string store, string tag, bool offline)
        {
            var snapshot = CachedSnapshot(store, offline, openShelf: true);
            if (snapshot == null || snapshot.Result.ETag != tag) return false;
            if (offline || snapshot.Usable(_clock(), false)) return true;

            // OnGUI runs several times per frame. Ask once per accepted snapshot,
            // including when the next response renews the same ETag.
            lock (_gate)
            {
                if (ReferenceEquals(snapshot, _shelfRefresh)) return true;
                _shelfRefresh = snapshot;
            }
            Fetch(store, _config.AppVersion, null, null, preferFreshCache: true);
            return CachedSnapshot(store, false, openShelf: true)?.Result.ETag == tag;
        }

        internal ShardPilotPromotionsSnapshot CachedSnapshot(string store, bool offline, bool openShelf = false)
        {
            if (_callbackHost == null || !_callbackHost.IsLive || !_hostCurrent()) return null;
            var scope = Scope(store);
            lock (_gate)
            {
                if (!_config.PromotionsEnabled || !ShardPilotPromotionsLineupWire.IsBearer(scope.Bearer) ||
                    BuildUrl(scope.Origin, scope.Workspace, scope.App, scope.Environment, store, "0", null) == null)
                {
                    Reset();
                    return null;
                }
                SelectScope(scope);
                return _current?.Usable(_clock(), offline, openShelf) == true ? _current : null;
            }
        }

        internal bool Fetch(string store, string appVersion, IReadOnlyList<string> placements,
            Action<ShardPilotPromotionsLineupResult> callback, bool preferFreshCache = false)
        {
            if (_callbackHost == null || !_callbackHost.IsLive || !_hostCurrent()) return false;
            var scope = Scope(store);
            var url = BuildUrl(scope.Origin, scope.Workspace, scope.App, scope.Environment, store, appVersion, placements);
            var bearer = scope.Bearer;
            var validScope = url != null && ShardPilotPromotionsLineupWire.IsBearer(bearer);
            long generation, sequence;
            ShardPilotPromotionsSnapshot previous;
            lock (_gate)
            {
                if (!_config.PromotionsEnabled || (!validScope && _scope != scope)) Reset();
                else if (validScope) SelectScope(scope);
                generation = _generation;
                sequence = ++_sequence;
                previous = _current;
            }

            bool Current()
            {
                if (_generation != generation) return false;
                if (_config.PromotionsEnabled && Scope(store) == scope) return true;
                Reset();
                return false;
            }
            var notify = _callbackHost.WrapCallback(callback, _hostCurrent, result =>
            {
                lock (_gate)
                    return result.Body == null || (Current() && result.ETag == _current?.Result.ETag)
                        ? result : new ShardPilotPromotionsLineupResult(error: "superseded");
            });
            if (!_config.PromotionsEnabled) { notify?.Invoke(new ShardPilotPromotionsLineupResult(error: "disabled")); return false; }
            if (!validScope)
            {
                var dotKey = IsDotSegment(scope.Workspace) || IsDotSegment(scope.App) || IsDotSegment(scope.Environment);
                notify?.Invoke(new ShardPilotPromotionsLineupResult(error: dotKey ? "invalid_scope_key" : "invalid_request"));
                return false;
            }
            if (preferFreshCache && previous?.Usable(_clock(), false) == true)
            {
                notify?.Invoke(previous.Result);
                return true;
            }

            var request = new ShardPilotHttpRequest
            {
                Method = "GET", Url = url, Bearer = bearer, RefuseRedirects = true,
                Timeout = _config.HttpTimeout,
                Headers = previous == null ? null : new Dictionary<string, string> { { "If-None-Match", previous.Result.ETag } },
                BeforeSend = () => { if (!_hostCurrent()) return false; lock (_gate) return Current(); }
            };
            var completed = 0;
            try
            {
                _sender.Send(request, response =>
                {
                    if (Interlocked.Exchange(ref completed, 1) != 0) return;
                    var outcome = Decode(response, store, previous, out var document);
                    ShardPilotPromotionsSnapshot accepted = null;
                    lock (_gate)
                    {
                        if (!_callbackHost.IsLive || !_hostCurrent() || !Current() || sequence <= _settled ||
                            (response?.StatusCode == 304 && outcome.Body != null && _current?.Result.ETag != previous?.Result.ETag))
                            outcome = new ShardPilotPromotionsLineupResult(error: "superseded");
                        else if (outcome.Body != null || response?.StatusCode == 401 || response?.StatusCode == 404)
                        {
                            _settled = sequence;
                            _shelfRefresh = null;
                            if (outcome.Body == null)
                            {
                                _settled = _sequence;
                                _current = null;
                                _cache?.Clear();
                            }
                            else
                            {
                                _current = accepted = new ShardPilotPromotionsSnapshot(outcome, _clock(), document);
                                _cache?.Store(_scopeKey, accepted);
                            }
                        }
                    }
                    if (_media != null && accepted != null)
                        _ = _media.Prefetch(accepted, () =>
                        {
                            lock (_gate) return _callbackHost.IsLive && _hostCurrent() && Current() && ReferenceEquals(_current, accepted);
                        }, CancellationToken.None);
                    notify?.Invoke(outcome);
                });
                return true;
            }
            catch (Exception)
            {
                if (Interlocked.Exchange(ref completed, 1) != 0) return true;
                notify?.Invoke(new ShardPilotPromotionsLineupResult(error: "transport_error"));
                return false;
            }
        }

        private static ShardPilotPromotionsLineupResult Decode(ShardPilotHttpResponse response, string store,
            ShardPilotPromotionsSnapshot previous, out Dictionary<string, object> document)
        {
            document = null;
            var body = response?.Body;
            var tag = response?.ETag;
            switch (response?.StatusCode)
            {
                case 401: return new ShardPilotPromotionsLineupResult(error: "invalid_credential");
                case 404: return new ShardPilotPromotionsLineupResult(error: "scope_not_found");
            }
            if (response == null || response.TransportError) return new ShardPilotPromotionsLineupResult(error: "transport_error");
            switch (response.StatusCode)
            {
                case 200:
                    if (ShardPilotPromotionsLineupWire.TryLineup(body, store, out document) && ShardPilotPromotionsLineupWire.MatchesTag(body, tag))
                        return new ShardPilotPromotionsLineupResult(body, tag);
                    break;
                case 304:
                    if (previous != null && string.IsNullOrEmpty(body) && tag == previous.Result.ETag)
                    {
                        document = previous.Document;
                        return previous.Result;
                    }
                    break;
                case 400: return Error(body, "invalid_request");
                case 429: return Error(body, "rate_limited", response.RetryAfterSeconds);
                case 503: return Error(body, "lineup_unavailable", response.RetryAfterSeconds);
                default: return new ShardPilotPromotionsLineupResult(error: "unexpected_status");
            }
            return new ShardPilotPromotionsLineupResult(error: "invalid_response");
        }
        private static ShardPilotPromotionsLineupResult Error(string body, string code, int retryAfter = 0) =>
            ShardPilotPromotionsLineupWire.IsError(body, code) && (code == "invalid_request" || retryAfter > 0)
                ? new ShardPilotPromotionsLineupResult(error: code, retryAfter: retryAfter)
                : new ShardPilotPromotionsLineupResult(error: "invalid_response");

        private static string BuildUrl(string origin, string workspace, string app, string environment, string store,
            string version, IReadOnlyList<string> placements)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsWellFormedOriginalString() ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/" ||
                !IsPathKey(workspace) || !IsPathKey(app) || !IsPathKey(environment) || !ShardPilotPromotionsLineupWire.IsKey(version) ||
                !ShardPilotPromotionsLineupWire.IsStore(store) || placements?.Count > 20) return null;
            var builder = new StringBuilder(origin.TrimEnd('/') + "/promotions/v1/" +
                Uri.EscapeDataString(workspace) + "/" + Uri.EscapeDataString(app) + "/" + Uri.EscapeDataString(environment) +
                "/lineup?store=" + Uri.EscapeDataString(store) + "&app_version=" + Uri.EscapeDataString(version));
            if (placements == null) return builder.ToString();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var placement in placements)
            {
                if (!ShardPilotPromotionsLineupWire.IsKey(placement) || !seen.Add(placement) || seen.Count > 20) return null;
                builder.Append("&placement=").Append(Uri.EscapeDataString(placement));
            }
            return builder.ToString();
        }
        private static bool IsPathKey(string value) => !IsDotSegment(value) && ShardPilotPromotionsLineupWire.IsKey(value);
        private static bool IsDotSegment(string value) => value == "." || value == "..";
    }
}
