using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ShardPilot
{
    internal sealed class ShardPilotPromotionsCounters
    {
        private const int MaxRows = 1024;
        internal readonly string Scope;
        private readonly string _file;
        private readonly Dictionary<string, long> _session = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, Row> _rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        private readonly Dictionary<string, Row> _unpersistedRows = new Dictionary<string, Row>(StringComparer.Ordinal);
        private bool _granted, _started, _returning, _purgeOwed, _child;
        private bool _visitedPlacement, _visitedInEarlierSession;
        private long _interstitials;

        private struct Row
        {
            internal long Day, Today, Total, Shown, Clicked;
            internal long Count(long day) => day <= Day ? Today : 0;
            internal void Show(long day, long ticks)
            {
                Today = Count(day) + 1;
                Day = Math.Max(Day, day);
                Total++;
                Shown = Math.Max(Shown, ticks);
            }
        }

        internal ShardPilotPromotionsCounters(string directory, string scope)
        {
            if (!ShardPilotPromotionsLineupWire.IsDigest(scope)) throw new ArgumentException(nameof(scope));
            Scope = scope;
            _file = Path.Combine(directory, "promotions", "counts-" + scope);
        }

        // Called only under the selection gate. Consent is supplied by the host for this purpose.
        internal void SetConsent(bool granted, bool child)
        {
            _child = child;
            var allowed = granted && !child;
            if (allowed && _granted) return;
            if (!allowed) _rows.Clear();
            _granted = allowed;
            _started = _returning = false;
            if (!allowed) _purgeOwed = true;
            if (_purgeOwed) Purge();
        }

        internal void ObserveChild(bool child)
        {
            if (child && !_child) SetConsent(false, true);
            else if (_purgeOwed) Purge();
            _child = child;
        }

        internal void StartSession()
        {
            _visitedInEarlierSession |= _visitedPlacement;
            _visitedPlacement = false;
            _session.Clear();
            _interstitials = 0;
            _unpersistedRows.Clear();
        }

        internal bool Allows(ShardPilotPromotionCard card, DateTimeOffset now, bool child)
        {
            if (card.Kind == "shelf") return true;
            _visitedPlacement = true;
            ObserveChild(child);
            if (!Begin() || (!_granted && card.Kind == "interstitial" && _interstitials != 0)) return false;
            var elapsed = now.UtcDateTime.Ticks;
            var day = now.Date.Ticks;
            var placement = Lookup("place", card.Placement, day);
            var promotion = Lookup("promo", card.Promotion, day);
            _session.TryGetValue(card.Placement, out var seen);
            return (card.PlacementCaps["skip_first_session"] is bool skip && (!skip || _returning || _visitedInEarlierSession)) &&
                Below(seen, card.PlacementCaps["per_session"]) && Below(placement.Count(day), card.PlacementCaps["per_day"]) &&
                Waited(elapsed, placement.Shown, (long)card.PlacementCaps["minimum_gap_minutes"], TimeSpan.TicksPerMinute) &&
                Below(promotion.Count(day), card.Caps["per_day"]) && Below(promotion.Total, card.Caps["lifetime"]) &&
                Waited(elapsed, promotion.Clicked, (long)card.Caps["rest_after_click_days"], TimeSpan.TicksPerDay);
        }

        internal bool Record(ShardPilotPromotionCard card, DateTimeOffset now, bool child, bool click)
        {
            if (card.Kind == "shelf") return true;
            ObserveChild(child);
            if (!(click ? Begin() : Allows(card, now, child))) return false;
            var placementKey = ShardPilotPromotionsCache.ScopeKey("place", card.Placement);
            var promoKey = ShardPilotPromotionsCache.ScopeKey("promo", card.Promotion);
            var rows = _granted ? _rows : _unpersistedRows;
            var additions = rows.ContainsKey(promoKey) ? 0 : 1;
            if (!click && !rows.ContainsKey(placementKey)) additions++;
            if (rows.Count + additions > MaxRows) return false;
            var elapsed = now.UtcDateTime.Ticks;
            rows.TryGetValue(promoKey, out var promotion);
            if (click) promotion.Clicked = Math.Max(promotion.Clicked, elapsed);
            else
            {
                rows.TryGetValue(placementKey, out var placement);
                placement.Show(now.Date.Ticks, elapsed);
                promotion.Show(now.Date.Ticks, elapsed);
                rows[placementKey] = placement;
                _session.TryGetValue(card.Placement, out var seen);
                _session[card.Placement] = seen + 1;
                if (card.Kind == "interstitial") _interstitials++;
            }
            rows[promoKey] = promotion;
            return !_granted || Persist();
        }

        private Row Lookup(string kind, string key, long day)
        {
            var digest = ShardPilotPromotionsCache.ScopeKey(kind, key);
            _rows.TryGetValue(digest, out var saved);
            _unpersistedRows.TryGetValue(digest, out var session);
            return new Row
            {
                Day = day,
                Today = saved.Count(day) + session.Count(day),
                Total = saved.Total + session.Total,
                Shown = Math.Max(saved.Shown, session.Shown),
                Clicked = Math.Max(saved.Clicked, session.Clicked)
            };
        }

        private static bool Below(long count, object bound) => !(bound is long limit) || count < limit;
        private static bool Waited(long now, long previous, long units, long width) =>
            previous == 0 || units == 0 || now - previous >= units * width;

        private bool Begin()
        {
            if (_purgeOwed) Purge();
            if (!_granted) return true;
            if (_purgeOwed) return false;
            if (_started) return true;
            try
            {
                var bytes = ShardPilotPromotionsCache.ReadFile(_file, MaxRows * 180);
                if (bytes.Length > MaxRows * 180) return false;
                var lines = Encoding.ASCII.GetString(bytes).Split('\n');
                if (lines[0] != "1" || lines.Length > MaxRows + 1) return false;
                var rows = new Dictionary<string, Row>(StringComparer.Ordinal);
                foreach (var line in lines.Skip(1))
                {
                    var c = line.Split('|');
                    if (c.Length != 6 || !ShardPilotPromotionsLineupWire.IsDigest(c[0]) || rows.ContainsKey(c[0]) ||
                        !Nonnegative(c[1], out var day) || !Nonnegative(c[2], out var today) || !Nonnegative(c[3], out var total) ||
                        !Nonnegative(c[4], out var shown) || !Nonnegative(c[5], out var clicked) || today > total) return false;
                    rows.Add(c[0], new Row { Day = day, Today = today, Total = total, Shown = shown, Clicked = clicked });
                }
                foreach (var row in rows) _rows.Add(row.Key, row.Value);
                _returning = _started = true;
                return true;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception error) when (ShardPilotPromotionsCache.IsStorageError(error)) { return false; }
            return _started = Persist();
        }

        private bool Persist()
        {
            try
            {
                var lines = _rows.Select(pair => FormattableString.Invariant(
                    $"{pair.Key}|{pair.Value.Day}|{pair.Value.Today}|{pair.Value.Total}|{pair.Value.Shown}|{pair.Value.Clicked}"));
                ShardPilotPromotionsCache.Publish(_file, Encoding.ASCII.GetBytes(string.Join("\n", new[] { "1" }.Concat(lines))));
                return true;
            }
            catch (Exception error) when (ShardPilotPromotionsCache.IsStorageError(error)) { return false; }
        }

        private void Purge()
        {
            try
            {
                var prefix = Path.GetFileName(_file) + ".";
                foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(_file), prefix + "*.tmp"))
                {
                    var name = Path.GetFileName(path);
                    if (name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".tmp", StringComparison.Ordinal) &&
                        name.Length == prefix.Length + 32 + ".tmp".Length &&
                        Guid.TryParseExact(name.Substring(prefix.Length, 32), "N", out _)) File.Delete(path);
                }
                File.Delete(_file);
                _purgeOwed = false;
            }
            catch (DirectoryNotFoundException) { _purgeOwed = false; }
            catch (Exception error) when (ShardPilotPromotionsCache.IsStorageError(error)) { }
        }

        private static bool Nonnegative(string value, out long result) =>
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result <= DateTime.MaxValue.Ticks;
    }
}
