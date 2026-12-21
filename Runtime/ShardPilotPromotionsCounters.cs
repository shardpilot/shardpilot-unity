using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ShardPilot
{
    internal sealed class ShardPilotPromotionsCounters
    {
        private const int MaxRows = 1024;
        internal readonly string Scope;
        private readonly string _file;
        private readonly Dictionary<string, Row> _rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        private bool _granted, _started, _returning, _purgeOwed, _child;

        // Only selection touches the dictionaries. Session publication swaps the
        // whole state without taking the selection lock or waiting for storage.
        private sealed class SessionCaps
        {
            internal readonly Dictionary<string, long> Seen = new Dictionary<string, long>(StringComparer.Ordinal);
            internal readonly Dictionary<string, Row> Unpersisted = new Dictionary<string, Row>(StringComparer.Ordinal);
            internal long Interstitials;
            internal volatile bool Visited;
            internal bool VisitedEarlier;
        }

        private SessionCaps _session = new SessionCaps();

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

        internal Action StartSession(bool provisional = false)
        {
            var next = new SessionCaps();
            SessionCaps previous;
            do
            {
                previous = Volatile.Read(ref _session);
                next.VisitedEarlier = previous.VisitedEarlier || previous.Visited;
            } while (!ReferenceEquals(Interlocked.CompareExchange(ref _session, next, previous), previous));

            if (!provisional) return null;
            return () => Interlocked.CompareExchange(ref _session, previous, next);
        }

        internal bool Allows(ShardPilotPromotionCard card, DateTimeOffset now, bool child) =>
            Allows(Volatile.Read(ref _session), card, now, child);

        private bool Allows(SessionCaps caps, ShardPilotPromotionCard card, DateTimeOffset now, bool child)
        {
            if (card.Kind == "shelf") return true;
            caps.Visited = true;
            ObserveChild(child);
            if (!Begin() || (!_granted && card.Kind == "interstitial" && caps.Interstitials != 0)) return false;
            var elapsed = now.UtcDateTime.Ticks;
            var day = now.Date.Ticks;
            var placement = Lookup(caps, "place", card.Placement, day);
            var promotion = Lookup(caps, "promo", card.Promotion, day);
            caps.Seen.TryGetValue(card.Placement, out var seen);
            return (card.PlacementCaps["skip_first_session"] is bool skip && (!skip || _returning || caps.VisitedEarlier)) &&
                Below(seen, card.PlacementCaps["per_session"]) && Below(placement.Count(day), card.PlacementCaps["per_day"]) &&
                Waited(elapsed, placement.Shown, (long)card.PlacementCaps["minimum_gap_minutes"], TimeSpan.TicksPerMinute) &&
                Below(promotion.Count(day), card.Caps["per_day"]) && Below(promotion.Total, card.Caps["lifetime"]) &&
                Waited(elapsed, promotion.Clicked, (long)card.Caps["rest_after_click_days"], TimeSpan.TicksPerDay);
        }

        internal bool Record(ShardPilotPromotionCard card, DateTimeOffset now, bool child, bool click)
        {
            if (card.Kind == "shelf") return true;
            ObserveChild(child);
            // Admission and the increment must use the same session.
            var caps = Volatile.Read(ref _session);
            if (!(click ? Begin() : Allows(caps, card, now, child))) return false;
            var placementKey = ShardPilotPromotionsCache.ScopeKey("place", card.Placement);
            var promoKey = ShardPilotPromotionsCache.ScopeKey("promo", card.Promotion);
            var rows = _granted ? _rows : caps.Unpersisted;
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
                caps.Seen.TryGetValue(card.Placement, out var seen);
                caps.Seen[card.Placement] = seen + 1;
                if (card.Kind == "interstitial") caps.Interstitials++;
            }
            rows[promoKey] = promotion;
            return !_granted || Persist();
        }

        private Row Lookup(SessionCaps caps, string kind, string key, long day)
        {
            var digest = ShardPilotPromotionsCache.ScopeKey(kind, key);
            _rows.TryGetValue(digest, out var saved);
            caps.Unpersisted.TryGetValue(digest, out var session);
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
