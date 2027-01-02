using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ShardPilot
{
    internal sealed class ShardPilotPromotionCard
    {
        private const int MaxShelfIconEdge = 1024;
        internal readonly string Placement, Kind, Promotion, Game, StoreId, Version, Title, Line, LocalPath, Tag, Store;
        internal readonly Dictionary<string, object> PlacementCaps, Caps;
        internal readonly long? Share;
        internal readonly string Tier;
        internal readonly int Weight;
        internal readonly string Demo, LinkCode;
        internal readonly long MinimumAge;
        internal readonly int ImageWidth, ImageHeight, ImageBytes;
        private readonly Dictionary<string, object> _window;

        internal ShardPilotPromotionCard(Dictionary<string, object> placement, Dictionary<string, object> entry,
            Dictionary<string, object> variant, Dictionary<string, object> text, string path, string tag, string store,
            Dictionary<string, object> rendition = null)
        {
            (Placement, Kind) = (Text(placement, "placement_key"), Text(placement, "kind"));
            (Promotion, Game, StoreId) = (Text(entry, "promotion_key"), Text(entry, "promoted_game_key"), Text(entry, "store_id"));
            if (store == "google_play" && Kind == "shelf" && entry.TryGetValue("link", out var link))
                LinkCode = Text((Dictionary<string, object>)link, "code");
            if (entry.TryGetValue("demo", out var demo) && ShardPilotPromotionsRuntime.StoreAddress(store, StoreId) != null)
            {
                Demo = Text((Dictionary<string, object>)demo, "url");
                MinimumAge = (long)entry["minimum_age"];
            }
            (Version, Title, Line) = (Text(variant, "creative_version_id"), Text(text, "title"), Text(text, "line"));
            (LocalPath, Tag, Store) = (path, tag, store);
            (PlacementCaps, Caps) = ((Dictionary<string, object>)placement["caps"], (Dictionary<string, object>)entry["caps"]);
            (Tier, Share, Weight) = (Text(entry, "tier"), entry["share_percent"] as long?, (int)(long)entry["weight"]);
            if (entry.TryGetValue("window", out var window)) _window = (Dictionary<string, object>)window;
            if (rendition != null)
                (ImageWidth, ImageHeight, ImageBytes) = ((int)(long)rendition["width_px"], (int)(long)rendition["height_px"], (int)(long)rendition["bytes"]);
        }

        internal bool IsInWindow(DateTimeOffset now) => _window != null && WindowIncludes(_window, now);

        internal static bool ShelfIconFits(long width, long height) =>
            width > 0 && width <= MaxShelfIconEdge && height > 0 && height <= MaxShelfIconEdge;

        internal static bool WindowIncludes(Dictionary<string, object> window, DateTimeOffset now)
        {
            var utc = Text(window, "basis") == "utc";
            var current = (utc ? now.UtcDateTime : now.DateTime).ToString(utc ? "yyyy-MM-dd'T'HH:mm:ss'Z'" : "yyyy-MM-dd'T'HH:mm:ss",
                CultureInfo.InvariantCulture);
            var start = Text(window, "start");
            var end = Text(window, "end");
            return (start == null || string.CompareOrdinal(current, start) >= 0) && (end == null || string.CompareOrdinal(current, end) < 0);
        }

        private static string Text(Dictionary<string, object> node, string key) => (string)node[key];
    }

    internal struct ShardPilotPromotionContext
    {
        internal DateTimeOffset LocalNow;
        internal int? Age;
        internal bool Child, PresentationAllowed, Offline;
        internal string Language, Orientation;
    }

    internal sealed class ShardPilotPromotionsSelection
    {
        private readonly object _gate = new object();
        private readonly ShardPilotPromotionsLineup _lineup;
        private readonly ShardPilotPromotionsCache _cache;
        private readonly ShardPilotPromotionsCounters _counters;
        private readonly Func<int, int> _draw;
        private static readonly string[] EligibleTiers = { "campaign", "normal" };

        internal ShardPilotPromotionsSelection(ShardPilotPromotionsLineup lineup, ShardPilotPromotionsCache cache,
            ShardPilotPromotionsCounters counters, Func<int, int> draw = null)
        {
            (_lineup, _cache, _counters, _draw) = (lineup, cache, counters, draw ?? new Random().Next);
        }

        internal void SetPromotionsCountersConsent(bool granted, bool child)
        {
            lock (_gate) _counters.SetConsent(granted, child);
        }

        internal Action StartSession(bool provisional = false) => _counters.StartSession(provisional);

        internal bool IsPromotionReady(string store, string placement, ShardPilotPromotionContext context)
        {
            lock (_gate)
            {
                var cards = Candidates(store, placement, context, applyCaps: true).ToArray();
                return cards.Length != 0 && (cards[0].Kind == "shelf" || cards.All(card => card.Tier == "filler") ||
                    cards.Any(card => card.Tier != "filler" && (card.Share ?? 100) > 0));
            }
        }

        internal IReadOnlyList<ShardPilotPromotionCard> GetPromotionLineup(string store, string placement, ShardPilotPromotionContext context)
        {
            lock (_gate)
            {
                var cards = Candidates(store, placement, context, applyCaps: true).ToArray();
                if (cards.Length == 0 || cards[0].Kind == "shelf") return cards;
                var slot = _draw(100);
                var remaining = 100;
                foreach (var tier in EligibleTiers)
                {
                    var group = cards.Where(card => card.Tier == tier).ToArray();
                    if (group.Length == 0) continue;
                    var share = (int)Math.Min(remaining, group[0].Share ?? remaining);
                    if (slot < share) return new[] { Weighted(group) };
                    slot -= share;
                    remaining -= share;
                }
                return cards.All(card => card.Tier == "filler") ? new[] { Weighted(cards) } : Array.Empty<ShardPilotPromotionCard>();
            }
        }

        internal bool IsCurrentLineup(ShardPilotPromotionCard card, bool offline) =>
            card?.Tag != null && _counters.Scope == _lineup.CounterScope &&
            _lineup.KeepShelfOpen(card.Store, card.Tag, offline);

        internal bool CanPlay(ShardPilotPromotionCard card, ShardPilotPromotionContext context)
        {
            if (context.Child)
            {
                lock (_gate) _counters.ObserveChild(true);
                return false;
            }
            if (card?.Demo == null || !context.PresentationAllowed ||
                _counters.Scope != _lineup.CounterScope || !card.IsInWindow(context.LocalNow)) return false;
            // An offline shelf can outlive its demo. A successful revalidation renews the same tag.
            var fresh = _lineup.CachedSnapshot(card.Store, offline: false);
            return fresh != null && fresh.Result.ETag == card.Tag &&
                (context.Age ?? (int)(long)fresh.Document["host_minimum_age"]) >= card.MinimumAge;
        }

        internal bool Record(ShardPilotPromotionCard card, ShardPilotPromotionContext context, bool click)
        {
            if (card == null) return false;
            lock (_gate)
            {
                var current = Candidates(card.Store, card.Placement, context, applyCaps: !click).FirstOrDefault(candidate =>
                    candidate.Tag == card.Tag && candidate.Promotion == card.Promotion && candidate.Version == card.Version);
                if (current == null) return false;
                var recorded = _counters.Record(current, context.LocalNow, context.Child, click);
                return click || recorded;
            }
        }

        private ShardPilotPromotionCard Weighted(ShardPilotPromotionCard[] group)
        {
            var slot = _draw(group.Sum(card => card.Weight));
            foreach (var card in group)
            {
                slot -= card.Weight;
                if (slot < 0) return card;
            }
            return group[group.Length - 1];
        }

        private IEnumerable<ShardPilotPromotionCard> Candidates(string store, string placementKey, ShardPilotPromotionContext context, bool applyCaps)
        {
            _counters.ObserveChild(context.Child);
            if (_counters.Scope != _lineup.CounterScope || !context.PresentationAllowed || context.Age < 0) yield break;
            var snapshot = _lineup.CachedSnapshot(store, context.Offline);
            if (snapshot == null || Text(snapshot.Document, "delivery") != "ready") yield break;
            var doc = snapshot.Document;
            var placement = Rows(doc, "placements").FirstOrDefault(row => Text(row, "placement_key") == placementKey);
            if (placement == null) yield break;
            var kind = Text(placement, "kind");
            var age = context.Age ?? (int)(long)doc["host_minimum_age"];
            if (context.Child) age = Math.Min(age, 17);
            foreach (var entry in Rows(placement, "entries"))
            {
                if (age < (long)entry["minimum_age"] ||
                    !ShardPilotPromotionCard.WindowIncludes((Dictionary<string, object>)entry["window"], context.LocalNow)) continue;
                var languages = Languages(context.Language, Text(entry, "default_language"));
                var text = Localized(Rows(entry, "texts"), languages).FirstOrDefault();
                if (text == null) continue;
                var variants = Localized(Rows(entry, "variants"), languages).Where(variant => CreativeFits(kind, variant, context.Orientation));
                foreach (var variant in variants)
                {
                    var found = Rows(variant, "renditions")
                        .Where(rendition => kind != "shelf" || ShardPilotPromotionCard.ShelfIconFits(
                            (long)rendition["width_px"], (long)rendition["height_px"]))
                        .Select(rendition => (Rendition: rendition,
                            Path: _cache.TryCreative(Text(rendition, "sha256"), (int)(long)rendition["bytes"])))
                        .FirstOrDefault(item => item.Path != null);
                    if (found.Path == null) continue;
                    var card = new ShardPilotPromotionCard(placement, entry, variant, text, found.Path, snapshot.Result.ETag, store, found.Rendition);
                    if (!applyCaps || _counters.Allows(card, context.LocalNow, context.Child)) yield return card;
                    break;
                }
            }
        }

        private static string[] Languages(string requested, string fallback)
        {
            var separator = requested?.IndexOf('-') ?? -1;
            return new[] { requested, separator < 0 ? null : requested.Substring(0, separator), fallback };
        }

        private static IEnumerable<Dictionary<string, object>> Localized(IEnumerable<Dictionary<string, object>> rows, string[] languages) =>
            languages.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(tag =>
                rows.Where(row => string.Equals(Text(row, "language"), tag, StringComparison.OrdinalIgnoreCase)));

        private static bool CreativeFits(string kind, Dictionary<string, object> variant, string orientation) =>
            kind == "shelf" ? Text(variant, "kind") == "icon" :
            Text(variant, "orientation") == orientation && Text(variant, "kind") == "image" ||
            kind == "native" && Text(variant, "kind") == "icon";

        private static string Text(Dictionary<string, object> node, string key) => (string)node[key];
        private static IEnumerable<Dictionary<string, object>> Rows(Dictionary<string, object> node, string key) =>
            ((List<object>)node[key]).Cast<Dictionary<string, object>>();
    }
}
