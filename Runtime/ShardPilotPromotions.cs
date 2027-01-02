using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShardPilot
{
    /// <summary>The host's local presentation decision and optional age and language.</summary>
    public sealed class ShardPilotPromotionOptions
    {
        public bool PresentationAllowed { get; set; }
        public bool Child { get; set; }
        public int? Age { get; set; }
        public string Language { get; set; }
        public string Orientation { get; set; }
        public bool Offline { get; set; }

        internal ShardPilotPromotionContext Capture() => new ShardPilotPromotionContext
        {
            PresentationAllowed = PresentationAllowed, Child = Child, Age = Age, Language = Language,
            Orientation = Orientation, Offline = Offline, LocalNow = DateTimeOffset.Now
        };
    }

    /// <summary>A verified card from the current Promotions lineup.</summary>
    public sealed class ShardPilotPromotion
    {
        internal readonly ShardPilotPromotionsRuntime Owner;
        internal readonly ShardPilotPromotionCard Card;
        internal bool Shown, Closed;
        internal ShardPilotPromotion(ShardPilotPromotionsRuntime owner, ShardPilotPromotionCard card)
            => (Owner, Card) = (owner, card);

        public string Title => Card.Title;
        public string Line => Card.Line;
        public string LocalImagePath => Card.LocalPath;
    }

    public static partial class ShardPilotSdk
    {
        public static bool RefreshPromotions(string store, IReadOnlyList<string> placements = null, Action<ShardPilotResult> callback = null) =>
            Client?.Promotions()?.Refresh(store, placements, callback) == true;

        public static bool IsPromotionReady(string store, string placement, ShardPilotPromotionOptions options) =>
            options != null && Client?.Promotions()?.Selection.IsPromotionReady(store, placement, options.Capture()) == true;

        public static IReadOnlyList<ShardPilotPromotion> GetPromotionLineup(string store, string placement, ShardPilotPromotionOptions options) =>
            options == null ? Array.Empty<ShardPilotPromotion>() :
                Client?.Promotions()?.Cards(store, placement, options.Capture()) ?? Array.Empty<ShardPilotPromotion>();

        public static void SetPromotionsCountersConsent(bool granted, bool child) =>
            Client?.Promotions()?.Selection.SetPromotionsCountersConsent(granted, child);

        public static bool ReportPromotionShown(ShardPilotPromotion promotion, ShardPilotPromotionOptions options) =>
            Client?.Promotions()?.Record(promotion, options, ShardPilotPromotionAction.Shown) == true;

        public static bool ReportPromotionClosed(ShardPilotPromotion promotion) =>
            Client?.Promotions()?.Record(promotion, null, ShardPilotPromotionAction.Closed) == true;

        public static bool ReportPromotionClicked(ShardPilotPromotion promotion, ShardPilotPromotionOptions options) =>
            Client?.Promotions()?.Record(promotion, options, ShardPilotPromotionAction.Clicked) == true;

        public static bool HasPromotionDemo(ShardPilotPromotion promotion, ShardPilotPromotionOptions options) =>
            Client?.Promotions()?.HasDemo(promotion, options) == true;

        public static bool OpenPromotionDemo(ShardPilotPromotion promotion, ShardPilotPromotionOptions options) =>
            Client?.Promotions()?.OpenDemo(promotion, options) == true;

        public static bool OpenPromotionStore(ShardPilotPromotion promotion, ShardPilotPromotionOptions options) =>
            Client?.Promotions()?.OpenStore(promotion, options) == true;
    }

    internal sealed class ShardPilotPromotionsRuntime
    {
        private readonly ShardPilotClient _host;
        private readonly ShardPilotPromotionsLineup _lineup;
        private readonly string _version;
        internal readonly Func<bool> Current;
        internal readonly ShardPilotPromotionsSelection Selection;

        internal ShardPilotPromotionsRuntime(ShardPilotClient host, ShardPilotConfig config, string directory, Func<bool> current)
        {
            _host = host;
            Current = current;
            _version = config.AppVersion;
            var cache = new ShardPilotPromotionsCache(directory);
            _lineup = new ShardPilotPromotionsLineup(config, new ShardPilotPromotionsSender(), current, cache,
                media: new ShardPilotPromotionsMedia(cache));
            Selection = new ShardPilotPromotionsSelection(_lineup, cache, new ShardPilotPromotionsCounters(directory, _lineup.CounterScope));
        }

        internal bool Refresh(string store, IReadOnlyList<string> placements, Action<ShardPilotResult> callback) =>
            _lineup.Fetch(store, _version, placements, result => callback?.Invoke(new ShardPilotResult(result.Body != null, result.Error, false)), preferFreshCache: true);

        internal IReadOnlyList<ShardPilotPromotion> Cards(string store, string placement, ShardPilotPromotionContext context) =>
            Selection.GetPromotionLineup(store, placement, context).Select(card => new ShardPilotPromotion(this, card)).ToArray();

        internal bool Record(ShardPilotPromotion promotion, ShardPilotPromotionOptions options, ShardPilotPromotionAction action,
            bool requireCurrentClick = false)
        {
            if (promotion == null || !ReferenceEquals(promotion.Owner, this) || promotion.Closed) return false;
            var occurredAt = DateTime.UtcNow;
            switch (action)
            {
                case ShardPilotPromotionAction.Shown:
                    if (promotion.Shown || options == null || !Selection.Record(promotion.Card, options.Capture(), click: false)) return false;
                    promotion.Shown = true;
                    break;
                case ShardPilotPromotionAction.Clicked:
                    if (!promotion.Shown || options == null) return false;
                    var eligible = Selection.Record(promotion.Card, options.Capture(), click: true);
                    if (requireCurrentClick && !eligible) return false;
                    break;
                case ShardPilotPromotionAction.Closed:
                    if (!promotion.Shown) return false;
                    promotion.Closed = true;
                    break;
                default: return false;
            }
            _host.RecordPromotionEvent(promotion.Card, action, occurredAt, preview: false);
            return true;
        }

        internal bool HasDemo(ShardPilotPromotion promotion, ShardPilotPromotionOptions options)
        {
            if (options == null || !Current()) return false;
            var card = promotion != null && ReferenceEquals(promotion.Owner, this) && !promotion.Closed ? promotion.Card : null;
            return Selection.CanPlay(card, options.Capture());
        }

        private string LinkForTap(ShardPilotPromotionCard card, ShardPilotPromotionOptions options) =>
            options != null && !options.Child && card.LinkCode != null && _host.PlayAttributionAllowed ? card.LinkCode : null;

        internal bool OpenDemo(ShardPilotPromotion promotion, ShardPilotPromotionOptions options, Func<string, bool> open = null)
        {
            if (!HasDemo(promotion, options) || !promotion.Shown) return false;
            // A mobile build can be missing the bridge. Never retry a launch that may already have started.
            var card = promotion.Card;
            var code = LinkForTap(card, options);
            var target = code == null ? card.Store + ":" + card.StoreId : "link:" + code;
            try { return (open ?? PresentDemo)(card.Demo + "#" + target); }
            catch (Exception) { return false; }
        }

#if UNITY_IOS && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal", EntryPoint = "ShardPilotPresentDemo")]
        private static extern int PresentSafari(string url);
#endif
        private static bool PresentDemo(string url)
        {
#if UNITY_IOS && !UNITY_EDITOR
            return PresentSafari(url) != 0;
#elif UNITY_ANDROID && !UNITY_EDITOR
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var tabs = new AndroidJavaClass("com.shardpilot.unity.ShardPilotDemo");
            return tabs.CallStatic<bool>("open", activity, url);
#else
            Application.OpenURL(url);
            return true;
#endif
        }

        internal bool OpenStore(ShardPilotPromotion promotion, ShardPilotPromotionOptions options, Action<string> open = null)
        {
            var address = StoreAddress(promotion?.Card.Store, promotion?.Card.StoreId);
            if (address == null || !Record(promotion, options, ShardPilotPromotionAction.Clicked, requireCurrentClick: true)) return false;
            var code = LinkForTap(promotion.Card, options);
            (open ?? Application.OpenURL)(code == null ? address : "https://shpl.app/l/" + code);
            return true;
        }

        internal static string StoreAddress(string store, string listing)
        {
            if (string.IsNullOrEmpty(listing)) return null;
            if (store == "google_play" && listing.All(c => char.IsLetterOrDigit(c) || c == '.' || c == '_'))
                return "https://play.google.com/store/apps/details?id=" + Uri.EscapeDataString(listing);
            if (store == "app_store" && listing.All(c => c >= '0' && c <= '9'))
                return "https://apps.apple.com/app/id" + listing;
            return null;
        }
    }

    public sealed partial class ShardPilotClient
    {
        private ShardPilotPromotionsRuntime _promotions;

        internal ShardPilotPromotionsRuntime Promotions()
        {
            if (!_config.PromotionsEnabled || !ShardPilotHostLifecycle.IsMainThread || !FetchOwnerCurrent || IntakeClosed) return null;
            if (_promotions != null) return _promotions;
            var directory = Application.persistentDataPath;
            return string.IsNullOrEmpty(directory) ? null : _promotions = new ShardPilotPromotionsRuntime(this, _config,
                directory, () => FetchOwnerCurrent && !IntakeClosed);
        }

        internal void RefreshDefaultPromotions()
        {
            if (!_config.PromotionsEnabled) return;
            var platform = ShardPilotEnvelopePlatform.Normalize(_config.Platform);
            var store = platform == "android" ? "google_play" : platform == "ios" ? "app_store" : null;
            if (store != null) Promotions()?.Refresh(store, null, null);
        }

        internal bool RecordPromotionEvent(ShardPilotPromotionCard card, ShardPilotPromotionAction action,
            DateTime occurredAt, bool preview)
        {
            if (!_config.PromotionsEnabled || card == null) return false;
            string name;
            switch (action)
            {
                case ShardPilotPromotionAction.Shown: name = ShardPilotPromotionsEvents.Shown; break;
                case ShardPilotPromotionAction.Clicked: name = ShardPilotPromotionsEvents.Clicked; break;
                case ShardPilotPromotionAction.Closed: name = ShardPilotPromotionsEvents.Closed; break;
                default: return false;
            }
            lock (_gate)
            {
                if (IntakeClosed || !TypedAnalyticsAdmittedLocked(name)) return false;
            }
            return EnqueueTypedEvent(name, ShardPilotPromotionsEvents.Properties(card, preview), out _, occurredAt);
        }
    }

    internal enum ShardPilotPromotionAction { Shown, Clicked, Closed }

    internal static class ShardPilotPromotionsEvents
    {
        internal const string Shown = "promotion_shown";
        internal const string Clicked = "promotion_clicked";
        internal const string Closed = "promotion_closed";

        internal static bool Managed(string name) => name == Shown || name == Clicked || name == Closed;

        internal static Dictionary<string, object> Properties(ShardPilotPromotionCard card, bool preview) =>
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "placement_key", card.Placement },
                { "promotion_key", card.Promotion },
                { "creative_version_id", card.Version },
                { "promoted_app_key", card.Game },
                { "store", card.Store },
                { "preview", preview }
            };
    }

}
