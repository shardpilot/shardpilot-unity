using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ShardPilot
{
    /// <summary>Identifier-free host context for preparing a consent screen.</summary>
    public sealed class ShardPilotConsentPolicyContext
    {
        public string AppUrl, WorkspaceKey, AppKey, EnvironmentKey, AppVersion, Locale, Platform;
        public string Store, StoreRegion;
        public ShardPilotConsentPolicyAgeBand AgeBand;
        public bool Advisory;
        /// <summary>Asks for the version 3 age and ads rules; off by default. A request that asks for them sends no age band.</summary>
        public bool AgeAdsRules;
        /// <summary>Optional total preparation deadline, a whole number of seconds from 1 to 10; null keeps two seconds.</summary>
        public TimeSpan? Deadline;
    }

    public sealed class ShardPilotConsentPolicyAgeBand
    {
        public string Vocabulary, Band;
    }

#nullable enable annotations
    /// <summary>Version of the detached advisory reference data.</summary>
    public sealed class ShardPilotConsentPolicyAdvisoryMatrix
    {
        public string DocsCommit { get; }
        public string FileSha256 { get; }
        public string Date { get; }
        internal ShardPilotConsentPolicyAdvisoryMatrix(string docsCommit, string fileSha256, string date)
        { DocsCommit = docsCommit; FileSha256 = fileSha256; Date = date; }
    }

    /// <summary>Detached reference data. It never grants consent or changes the local decision.</summary>
    public sealed class ShardPilotConsentPolicyAdvisory
    {
        public string Jurisdiction { get; }
        public string? Estimate { get; }
        public string RowId { get; }
        public string RowStatus { get; }
        public string RowBasis { get; }
        public string AdvisoryBasis { get; }
        public ShardPilotConsentPolicyAdvisoryMatrix Matrix { get; }
        public string ResolvedBy { get; }
        internal ShardPilotConsentPolicyAdvisory(string jurisdiction, string? estimate, string rowId,
            string rowStatus, string rowBasis, string advisoryBasis, ShardPilotConsentPolicyAdvisoryMatrix matrix, string resolvedBy)
        {
            Jurisdiction = jurisdiction; Estimate = estimate; RowId = rowId; RowStatus = rowStatus;
            RowBasis = rowBasis; AdvisoryBasis = advisoryBasis; Matrix = matrix; ResolvedBy = resolvedBy;
        }
    }

    /// <summary>One half-open age range: from MinAge up to, but not including, MaxAgeExclusive.</summary>
    public sealed class ShardPilotAgeRange
    {
        public int MinAge { get; }
        public int MaxAgeExclusive { get; }
        internal ShardPilotAgeRange(int minAge, int maxAgeExclusive) { MinAge = minAge; MaxAgeExclusive = maxAgeExclusive; }
    }

    /// <summary>The EEA rule for admitted players aged 13-15: the digital consent age, and what serves below it.</summary>
    public sealed class ShardPilotTeenAdsRules
    {
        /// <summary>The age from 13 to 16 at which a player can consent for themselves.</summary>
        public int DigitalConsentAge { get; }
        /// <summary>What serves below that age: no_consent_only.</summary>
        public string BelowDigitalConsentMode { get; }
        internal ShardPilotTeenAdsRules(int digitalConsentAge, string belowDigitalConsentMode)
        { DigitalConsentAge = digitalConsentAge; BelowDigitalConsentMode = belowDigitalConsentMode; }
    }

    /// <summary>Version 3 age and ads rules exactly as the server sent them. The SDK neither stores nor applies them.</summary>
    public sealed class ShardPilotAgeAdsRules
    {
        public string RulesVersion { get; }
        public int MinimumAdmissionAge { get; }
        public int MinimumPersonalisedAdsAge { get; }
        /// <summary>The age from which the game may measure its own advertising. Nothing to compare while nobody has asked the age.</summary>
        public int MinimumAdMeasurementAge { get; }
        /// <summary>True where a game for a general audience of 13 and older may start without asking the player's age. The game
        /// then declares that nobody asked it: see <see cref="ShardPilotClient.RecordNonObjection"/>. False, or no rules at all:
        /// ask the age first.</summary>
        public bool StartWithoutAgeQuestion { get; }
        public bool AdSdkConsentWindowRequired { get; }
        public IReadOnlyList<ShardPilotAgeRange> AdSdkSeparateConsentAgeRanges { get; }
        /// <summary>How adults choose personalised ads: consent_window, opt_out or opt_in.</summary>
        public string PersonalisedAdsMode { get; }
        /// <summary>The EEA teen rule; null outside the EEA.</summary>
        public ShardPilotTeenAdsRules? TeenAds { get; }
        public string? AdmissionTextId { get; }
        public string? ConsentWindowTextId { get; }
        public string? SeparateAdsConsentTextId { get; }
        internal ShardPilotAgeAdsRules(string rulesVersion, int minimumAdmissionAge, int minimumPersonalisedAdsAge,
            int minimumAdMeasurementAge, bool startWithoutAgeQuestion, bool consentWindowRequired, IReadOnlyList<ShardPilotAgeRange> ranges, string mode, ShardPilotTeenAdsRules? teenAds, string? admission, string? consentWindow,
            string? separateAdsConsent)
        {
            RulesVersion = rulesVersion; MinimumAdmissionAge = minimumAdmissionAge; MinimumPersonalisedAdsAge = minimumPersonalisedAdsAge;
            MinimumAdMeasurementAge = minimumAdMeasurementAge; StartWithoutAgeQuestion = startWithoutAgeQuestion;
            AdSdkConsentWindowRequired = consentWindowRequired; AdSdkSeparateConsentAgeRanges = ranges; PersonalisedAdsMode = mode; TeenAds = teenAds;
            AdmissionTextId = admission; ConsentWindowTextId = consentWindow; SeparateAdsConsentTextId = separateAdsConsent;
        }
    }
#nullable restore annotations

    /// <summary>A local strict decision. It never grants analytics or enables capture.</summary>
    public sealed class ShardPilotConsentPolicyDecision
    {
        public string Regime => "STRICT_OPT_IN";
        public string CrashProfile => "off";
        public string ServerAnalytics => "denied";
        public string ChildRules => "minimised";
        public string AnalyticsChoiceDefault => "off";
        public bool ExplicitGrantRequired => true;
        public bool PlanUsed => false;
        public string[] OperationBlocks => null;
        public string OperationBlocksSource => "none";
        public string Reason { get; }
#nullable enable annotations
        public ShardPilotConsentPolicyAdvisory? Advisory { get; }
        public ShardPilotAgeAdsRules? AgeAdsRules { get; }
#nullable restore annotations
        internal ShardPilotConsentPolicyDecision(string reason, ShardPilotConsentPolicyAdvisory advisory = null, ShardPilotAgeAdsRules rules = null)
        { Reason = reason; Advisory = advisory; AgeAdsRules = rules; }
    }

    internal static class ShardPilotConsentPolicy
    {
        internal static Func<IShardPilotHttpRequestSender> SenderFactoryForTesting;
        internal static Func<double> ClockForTesting;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly object OrderGate = new object();
        // A cold request over a mobile network can take several seconds.
        // The service answers with the version that was asked for, or without rules.
        private const long RulesSchema = 3;
        private const double DefaultDeadlineSeconds = 15, MinDeadlineSeconds = 1, MaxDeadlineSeconds = 15;
        private enum LaunchMark { Ready, InFlight, Spent }
        private static string _context;
        private static long _epoch;
        private static long _launchClaim;
        private static LaunchMark _launch = LaunchMark.Ready;

        internal static void ResetLaunch()
        {
            lock (OrderGate) { _launch = LaunchMark.Ready; _launchClaim++; }
        }

        private static long ClaimLaunch()
        {
            lock (OrderGate)
            {
                if (_launch != LaunchMark.Ready) return 0;
                _launch = LaunchMark.InFlight;
                return ++_launchClaim;
            }
        }

        private static void FinishLaunch(long claim, bool restore)
        {
            if (claim == 0) return;
            lock (OrderGate)
            {
                if (_launch != LaunchMark.InFlight || _launchClaim != claim) return;
                _launch = restore ? LaunchMark.Ready : LaunchMark.Spent;
            }
        }

        internal static void Invalidate()
        {
            lock (OrderGate) _epoch++;
        }

        internal static void Prepare(ShardPilotConsentPolicyContext context, Action<ShardPilotConsentPolicyDecision> callback)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            Action unregister = null;
            Action<ShardPilotConsentPolicyDecision> takeCallback()
            {
                var host = Interlocked.Exchange(ref callback, null);
                if (host != null) Interlocked.Exchange(ref unregister, null)?.Invoke();
                return host;
            }
            void settle(string reason) => Notify(takeCallback(), reason);
            string root, body = null, asker;
            Dictionary<string, object> fields;
            try
            {
                if (!Request(context, out root, out fields, out asker)) { settle("invalid_request"); return; }
            }
            catch { settle("invalid_request"); return; }

            var limit = context.Deadline?.TotalSeconds ?? DefaultDeadlineSeconds;
            // Elapsed time, not the wall clock: a phone often corrects its clock when the network comes up, and that is when this runs.
            var clock = ClockForTesting ?? MonotonicSeconds;
            var started = ReadClock(clock);
            bool due(double now) => now >= started + limit;
            long epoch;
            lock (OrderGate)
            {
                // Requests of one scope, version, language, platform, store and age stand side by side, whatever each asks for, and
                // every caller gets its own answer. A change of any of these ends the earlier ones.
                var key = root + "\n" + asker;
                if (_context != key) { _context = key; _epoch++; }
                epoch = _epoch;
            }
            if (double.IsNaN(started)) { settle("clock_unavailable"); return; }
            long launchClaim = 0;
            var request = new ShardPilotHttpRequest
            {
                Method = "POST", Url = root + "/api/cp/v1/consent/policy",
                ContentType = "application/json",
                Timeout = TimeSpan.FromSeconds(limit), RefuseRedirects = true
            };
            request.BeforeSend = () =>
            {
                if (Volatile.Read(ref callback) == null) return false;
                var now = ReadClock(clock);
                var reason = PendingReason(now, started, limit, epoch);
                if (reason == null && due(now)) reason = "deadline_exceeded";
                if (reason != null) { FinishLaunch(Volatile.Read(ref launchClaim), true); settle(reason); return false; }
                request.Timeout = TimeSpan.FromSeconds(Math.Max(0.001, started + limit - now));
                return true;
            };
            void complete(ShardPilotHttpResponse response, string fallback = null)
            {
                var host = takeCallback();
                if (host == null) return;
                var arrived = ReadClock(clock);
                // An answer of any HTTP status or the end of the deadline uses the mark up;
                // ending before the deadline without a status gives the mark back to the next request.
                var restore = fallback != "deadline_exceeded" && !due(arrived) && (response == null || response.StatusCode <= 0);
                FinishLaunch(Volatile.Read(ref launchClaim), restore);
                var reason = PendingReason(arrived, started, limit, epoch);
                ShardPilotConsentPolicyAdvisory advisory = null; ShardPilotAgeAdsRules rules = null;
                if (reason == null) reason = due(arrived) ? "deadline_exceeded" : fallback;
                if (reason == null) reason = ResponseReason(response, body, out advisory, out rules);
                Notify(host, reason, advisory, rules);
            }

            try
            {
                var dispatcher = ShardPilotDispatcher.Instance;
                void tick() { if (due(ReadClock(clock))) complete(null, "deadline_exceeded"); }
                void retired() => complete(null, "transport_error");
                unregister = () => dispatcher.UnregisterConsentPolicyDeadline(tick, retired);
                dispatcher.RegisterConsentPolicyDeadline(tick, retired);
                if (Volatile.Read(ref callback) == null) return;
                var sender = SenderFactoryForTesting == null
                    ? new ShardPilotUnityHttpRequestSender(dispatcher) : SenderFactoryForTesting();
                if (sender == null) { settle("transport_unavailable"); return; }
                var claim = ClaimLaunch();
                Volatile.Write(ref launchClaim, claim);
                if (Volatile.Read(ref callback) == null) { FinishLaunch(claim, true); return; }
                if (claim != 0) fields["launch"] = "first";
                body = ShardPilotJson.CaptureMap(fields);
                request.Body = body;
                sender.Send(request, response => complete(response));
            }
            catch { FinishLaunch(Volatile.Read(ref launchClaim), true); settle("transport_error"); }
        }

        private static double MonotonicSeconds() =>
            (double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;

        private static void Notify(Action<ShardPilotConsentPolicyDecision> callback, string reason, ShardPilotConsentPolicyAdvisory advisory = null,
            ShardPilotAgeAdsRules rules = null)
        {
            try { callback?.Invoke(new ShardPilotConsentPolicyDecision(reason, advisory, rules)); }
            catch { /* A host callback cannot break transport completion. */ }
        }

        private static double ReadClock(Func<double> clock)
        {
            try { var value = clock(); return double.IsInfinity(value) ? double.NaN : value; }
            catch { return double.NaN; }
        }

        private static string ClockRefusal(double now, double started, double limit)
        {
            if (double.IsNaN(now)) return "clock_unavailable";
            if (now < started) return "clock_regressed";
            return now > started + limit ? "deadline_exceeded" : null;
        }

        private static string PendingReason(double now, double started, double limit, long epoch)
        {
            var clock = ClockRefusal(now, started, limit);
            if (clock == "clock_unavailable" || clock == "clock_regressed") return clock;
            lock (OrderGate) return epoch != _epoch ? "invalidated" : clock;
        }

        private static HashSet<string> Names(string value) => new HashSet<string>(
            value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        private static Dictionary<string, object> Map(object value) => value as Dictionary<string, object>;
        private static object Member(Dictionary<string, object> map, string key) => map != null && map.TryGetValue(key, out var value) ? value : null;
        private static bool OneOf(object value, params string[] choices) => value is string text && System.Array.IndexOf(choices, text) >= 0;
        private static bool Shape(Dictionary<string, object> map, string required, string optional = "", string nullable = "")
        {
            if (map == null) return false;
            var needed = Names(required); var allowed = Names(required + " " + optional); var nulls = Names(nullable);
            return needed.All(map.ContainsKey) && map.All(pair => allowed.Contains(pair.Key) && (pair.Value != null || nulls.Contains(pair.Key)));
        }

        private static string ResponseReason(ShardPilotHttpResponse response, string requestBody, out ShardPilotConsentPolicyAdvisory advisory,
            out ShardPilotAgeAdsRules rules)
        {
            advisory = null; rules = null;
            if (response == null || response.TransportError) return "transport_error";
            try
            {
                Dictionary<string, object> plan, request; Dictionary<string, string> raw;
                if (!Bounded(response.Body, 16 * 1024) || !ShardPilotJsonParser.TryParseUniqueObject(response.Body, out plan, out raw)) return "invalid_response";
                var reason = Member(plan, "reason");
                var refusal = response.StatusCode < 200 || response.StatusCode >= 300 || reason != null;
                if ((reason != null && !(reason is string)) || !ShardPilotJsonParser.TryParseObject(requestBody, out request) ||
                    !ValidPlan(plan, request, refusal)) return "invalid_response";
                if (refusal)
                    return OneOf(reason, "invalid_request", "invalid_scope", "store_region_not_accepted", "unsupported_app_version", "policy_unavailable")
                        ? (string)reason : "policy_unavailable";
                advisory = CopyAdvisory(Map(Member(plan, "advisory")));
                rules = Rules(Map(Member(plan, "age_ads_rules")));
                return "plan_unsigned";
            }
            catch { return "invalid_response"; }
        }

        private static ShardPilotConsentPolicyAdvisory CopyAdvisory(Dictionary<string, object> advisory)
        {
            if (advisory == null) return null;
            var matrix = Map(advisory["matrix"]);
            return new ShardPilotConsentPolicyAdvisory((string)advisory["jurisdiction"], (string)advisory["estimate"],
                (string)advisory["row_id"], (string)advisory["row_status"], (string)advisory["row_basis"], (string)advisory["advisory_basis"],
                new ShardPilotConsentPolicyAdvisoryMatrix((string)matrix["docs_commit"], (string)matrix["file_sha256"], (string)matrix["date"]),
                (string)advisory["resolved_by"]);
        }

        private static bool ValidPlan(Dictionary<string, object> plan, Dictionary<string, object> request, bool refusal)
        {
            if (!Shape(plan, "regime flags policy_version consent_text_version presented_language scope signals_used band_vocabulary band_vocabulary_version expires_at max_age_seconds signature basis", "reason advisory age_ads_rules", "signature")) return false;
            if (!OneOf(plan["regime"], "STRICT_OPT_IN", "SOFT_OPT_OUT", "UNKNOWN") || plan["signature"] != null) return false;
            var flags = Map(plan["flags"]); var scope = Map(plan["scope"]); var basis = Map(plan["basis"]);
            if (!Shape(flags, "crash_profile server_analytics child_rules operation_blocks") ||
                !Shape(scope, "workspace_key app_key environment_key") || !Shape(basis, "character table_provenance notice")) return false;
            if (!OneOf(flags["crash_profile"], "off", "minimal_diagnostics_for_minors") ||
                !OneOf(flags["server_analytics"], "denied") || !OneOf(flags["child_rules"], "minimised")) return false;
            var blocks = flags["operation_blocks"] as List<object>;
            if (blocks == null || blocks.Count > 64 || !blocks.All(item => Bounded(item as string, 64))) return false;
            if (!Version(plan["policy_version"] as string) || !Version(plan["consent_text_version"] as string) ||
                !Bounded(plan["presented_language"] as string, 35) || !Bounded(plan["band_vocabulary"] as string, 32) ||
                !Bounded(plan["band_vocabulary_version"] as string, 32)) return false;
            if (!OneOf(basis["character"], "informational_reference") || !OneOf(basis["table_provenance"], "ai_draft", "owner_accepted") ||
                !Bounded(basis["notice"] as string, 2048)) return false;
            // A refusal asserts no caller scope; its string fields may be empty.
            var scopeValid = refusal ? scope.Values.All(value => value is string text && Utf8.GetByteCount(text) <= 64) :
                Names("workspace_key app_key environment_key").All(key => Equals(scope[key], request[key]));
            if (!scopeValid) return false;
            var signals = plan["signals_used"] as List<object>;
            if (signals == null || signals.Count > 16) return false;
            foreach (var item in signals)
            {
                var signal = Map(item);
                if (!Shape(signal, "name available", "reason") || !Bounded(signal["name"] as string, 64) || !(signal["available"] is bool)) return false;
                if ((bool)signal["available"] ? signal.ContainsKey("reason") :
                    !OneOf(Member(signal, "reason"), "source_not_permitted", "source_unavailable", "not_enabled_in_release")) return false;
            }
            if (!Bounded(plan["expires_at"] as string, 64) || !Timestamp(plan["expires_at"] as string, out _)) return false;
            // The plan has just come from the service and is used once, so the device's own clock, which may be wrong, has no say here.
            var age = plan["max_age_seconds"];
            if (!(age is long whole && whole >= 0) && !(age is double number && number >= 0 && !double.IsInfinity(number) && Math.Floor(number) == number)) return false;
            // Rules are taken only on a resolved reply to a request that asked for them, and only whole.
            if (plan.ContainsKey("age_ads_rules") && (refusal || !Equals(Member(request, "age_ads_rules_schema"), RulesSchema) ||
                Rules(Map(plan["age_ads_rules"])) == null)) return false;
            return !plan.ContainsKey("advisory") || !refusal && Equals(Member(request, "advisory"), true) && ValidAdvisory(Map(plan["advisory"]));
        }

        private static ShardPilotAgeAdsRules Rules(Dictionary<string, object> map)
        {
            if (!Shape(map, "schema_version rules_version minimum_admission_age minimum_personalised_ads_age minimum_ad_measurement_age " +
                "start_without_age_question ad_sdk_consent_window_required ad_sdk_separate_consent_age_ranges personalised_ads_mode teen_ads text_ids",
                "", "teen_ads")) return null;
            var texts = Map(map["text_ids"]); var ranges = map["ad_sdk_separate_consent_age_ranges"] as List<object>;
            if (!Equals(map["schema_version"], RulesSchema) || !(map["rules_version"] is string version) || !Regex.IsMatch(version, @"\Asha256:[a-f0-9]{64}\z") ||
                !Age(map["minimum_admission_age"], 13, 150, out var admission) || !Age(map["minimum_personalised_ads_age"], 18, 150, out var personalised) ||
                !Age(map["minimum_ad_measurement_age"], 13, 150, out var measurement) || !(map["start_without_age_question"] is bool start) ||
                !(map["ad_sdk_consent_window_required"] is bool window) || ranges == null || ranges.Count > 69 ||
                !OneOf(map["personalised_ads_mode"], "consent_window", "opt_out", "opt_in") ||
                !Shape(texts, "", "admission consent_window separate_ads_consent") ||
                !texts.Values.All(id => id is string text && Regex.IsMatch(text, @"\A[a-z][a-z0-9_]{0,63}\z"))) return null;
            // A place whose own rules need the age cannot let the game start without it.
            if (start && (admission > 13 || window || ranges.Count > 0)) return null;
            ShardPilotTeenAdsRules teen = null;
            if (Member(map, "teen_ads") != null)
            {
                // An EEA teen rule needs Google's window as the adult path: required window and consent_window mode.
                var rule = Map(Member(map, "teen_ads"));
                if (!Shape(rule, "digital_consent_age below_digital_consent_mode") || !Age(rule["digital_consent_age"], 13, 16, out var consentAge) ||
                    !Equals(rule["below_digital_consent_mode"], "no_consent_only") || !window ||
                    !Equals(map["personalised_ads_mode"], "consent_window")) return null;
                teen = new ShardPilotTeenAdsRules(consentAge, "no_consent_only");
            }
            var typed = new List<ShardPilotAgeRange>();
            foreach (var item in ranges)
            {
                var range = Map(item);
                if (!Shape(range, "min_age max_age_exclusive") || !Age(range["min_age"], 13, 150, out var min) ||
                    !Age(range["max_age_exclusive"], 14, 151, out var max) || min >= max) return null;
                typed.Add(new ShardPilotAgeRange(min, max));
            }
            return new ShardPilotAgeAdsRules(version, admission, personalised, measurement, start, window, typed.AsReadOnly(), (string)map["personalised_ads_mode"], teen,
                Member(texts, "admission") as string, Member(texts, "consent_window") as string, Member(texts, "separate_ads_consent") as string);
        }

        private static bool Age(object value, int minimum, int maximum, out int age)
        {
            age = value is long whole && whole >= minimum && whole <= maximum ? (int)whole : 0;
            return age != 0;
        }

        private static bool ValidAdvisory(Dictionary<string, object> advisory)
        {
            if (!Shape(advisory, "jurisdiction estimate row_id row_status row_basis advisory_basis matrix resolved_by", "", "estimate")) return false;
            var jurisdiction = advisory["jurisdiction"] as string;
            if (jurisdiction == null || !Regex.IsMatch(jurisdiction, @"\A(?:[A-Z]{2}|OTHER)\z") || !Equals(advisory["row_id"], jurisdiction)) return false;
            if (advisory["estimate"] != null && !OneOf(advisory["estimate"], "STRICT_OPT_IN", "SOFT_OPT_OUT")) return false;
            if (jurisdiction == "OTHER" && advisory["estimate"] != null ||
                !OneOf(advisory["resolved_by"], "server_country", "unknown") || Equals(advisory["resolved_by"], "unknown") && jurisdiction != "OTHER") return false;
            if (!OneOf(advisory["row_status"], "COUNSEL_PENDING") || !OneOf(advisory["row_basis"], "ai_draft")) return false;
            var text = advisory["advisory_basis"] as string;
            if (!Bounded(text, 2048) || text.Any(c => c < 32 || c >= 127 && c <= 159)) return false;
            var matrix = Map(advisory["matrix"]);
            if (!Shape(matrix, "docs_commit file_sha256 date") ||
                !Regex.IsMatch(matrix["docs_commit"] as string ?? "", @"\A[0-9a-f]{40}\z") ||
                !Regex.IsMatch(matrix["file_sha256"] as string ?? "", @"\A[0-9a-f]{64}\z")) return false;
            var date = matrix["date"] as string;
            return date != null && date.Length == 10 && Timestamp(date + "T00:00:00Z", out _);
        }

        internal static bool CalendarDate(string value) => value != null && value.Length == 10 &&
            Timestamp(value + "T00:00:00Z", out _);

        // Keep the timestamp grammar's calendar and offset rules without date normalization.
        private static bool Timestamp(string value, out double timestamp)
        {
            timestamp = 0;
            if (value == null) return false;
            var match = Regex.Match(value, @"\A([0-9]{4})-([0-9]{2})-([0-9]{2})(?:T|t)([0-9]{2}):([0-9]{2}):([0-9]{2})(?:\.[0-9]+)?([Zz]|[+-][0-9]{2}:[0-9]{2})\z");
            if (!match.Success) return false;
            var parts = Enumerable.Range(1, 6).Select(i => int.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture)).ToArray();
            var year = parts[0]; var month = parts[1]; var day = parts[2];
            var leap = year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);
            var days = new[] { 31, leap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };
            if (month < 1 || month > 12 || day < 1 || day > days[month - 1] || parts[3] > 23 || parts[4] > 59 || parts[5] > 59) return false;
            var zone = match.Groups[7].Value; var offset = 0;
            if (zone.Length > 1)
            {
                var hours = int.Parse(zone.Substring(1, 2), CultureInfo.InvariantCulture); var minutes = int.Parse(zone.Substring(4, 2), CultureInfo.InvariantCulture);
                if (hours > 23 || minutes > 59 || zone == "-00:00") return false;
                offset = (hours * 3600 + minutes * 60) * (zone[0] == '-' ? -1 : 1);
            }
            year -= month <= 2 ? 1 : 0;
            var era = (year >= 0 ? year : year - 399) / 400; var yoe = year - era * 400;
            var doy = (153 * (month + (month > 2 ? -3 : 9)) + 2) / 5 + day - 1;
            var doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
            timestamp = (era * 146097L + doe - 719468) * 86400 + parts[3] * 3600 + parts[4] * 60 + parts[5] - offset;
            return true;
        }

        private static bool Bounded(string value, int maximum)
        {
            return !string.IsNullOrEmpty(value) && Utf8.GetByteCount(value) <= maximum;
        }

        private static bool Version(string value)
        {
            if (!Bounded(value, 64)) return false;
            foreach (var c in value)
                if (!(c >= 'a' && c <= 'z') && !(c >= 'A' && c <= 'Z') &&
                    !(c >= '0' && c <= '9') && c != '.' && c != '_' && c != '+' && c != '/' && c != '-') return false;
            return true;
        }

        // The optional age hint is bounded in Unicode scalar values. Other
        // request fields and the response retain their own byte limits.
        private static bool ValidAgeMember(string value)
        {
            if (value == null || value.Length > 64 || string.IsNullOrWhiteSpace(value)) return false;
            var count = 0;
            for (var i = 0; i < value.Length; i++)
            {
                if (++count > 32) return false;
                if (!char.IsSurrogate(value[i])) continue;
                if (!char.IsSurrogatePair(value, i)) return false;
                i++;
            }
            return true;
        }

        // asker: the request without its questions or launch mark.
        private static bool Request(ShardPilotConsentPolicyContext context, out string root, out Dictionary<string, object> fields, out string asker)
        {
            root = asker = null; fields = null;
            if (context == null || !Bounded(context.AppUrl?.Trim(), 256) ||
                !Bounded(context.WorkspaceKey, 64) || !Bounded(context.AppKey, 64) ||
                !Bounded(context.EnvironmentKey, 64) || !Version(context.AppVersion) ||
                !Bounded(context.Locale, 35) || string.IsNullOrEmpty(context.Platform) || context.StoreRegion != null) return false;
            // Whole seconds only: UnityWebRequest.timeout counts whole seconds and cannot enforce a fraction.
            if (context.Deadline is TimeSpan d && !(d.TotalSeconds >= MinDeadlineSeconds && d.TotalSeconds <= MaxDeadlineSeconds && d.TotalSeconds == Math.Floor(d.TotalSeconds))) return false;
            if (context.Store != null && context.Store != "steam" && context.Store != "apple" &&
                context.Store != "google_play" && context.Store != "standalone") return false;
            var age = context.AgeBand;
            if (age != null && (context.AgeAdsRules || !ValidAgeMember(age.Vocabulary) || !ValidAgeMember(age.Band))) return false;
            root = ShardPilotConfig.NormalizePolicyEndpoint(context.AppUrl);
            fields = new Dictionary<string, object>
            {
                { "workspace_key", context.WorkspaceKey }, { "app_key", context.AppKey },
                { "environment_key", context.EnvironmentKey }, { "app_version", context.AppVersion },
                { "locale", context.Locale }, { "platform", ShardPilotEnvelopePlatform.Normalize(context.Platform) }
            };
            if (context.Store != null) fields.Add("store", context.Store);
            if (age != null) fields.Add("age_band", new Dictionary<string, object>
                { { "vocabulary", age.Vocabulary }, { "band", age.Band } });
            asker = ShardPilotJson.CaptureMap(fields);
            if (context.Advisory) fields.Add("advisory", true);
            if (context.AgeAdsRules) fields.Add("age_ads_rules_schema", RulesSchema);
            return true;
        }
    }
}
