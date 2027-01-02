using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ShardPilot
{
    internal sealed class ShardPilotPromotionsSnapshot
    {
        internal readonly ShardPilotPromotionsLineupResult Result;
        internal readonly DateTimeOffset FetchedAt;
        internal readonly Dictionary<string, object> Document;

        internal ShardPilotPromotionsSnapshot(ShardPilotPromotionsLineupResult result, DateTimeOffset fetchedAt,
            Dictionary<string, object> document)
        {
            (Result, FetchedAt, Document) = (result, fetchedAt, document);
        }

        internal bool Usable(DateTimeOffset now, bool offline, bool openShelf = false)
        {
            if (now < FetchedAt) return false;
            var key = offline ? "offline_limit_seconds" : "max_age_seconds";
            var grace = openShelf && !offline ? 60 : 0;
            if (now - FetchedAt >= TimeSpan.FromSeconds((long)Document[key] + grace)) return false;
            return offline || Document["resume_at"] == null || ShardPilotServerClock.At(now.UtcDateTime) < DateTimeOffset.Parse(
                (string)Document["resume_at"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        }
    }

    internal sealed class ShardPilotPromotionsCache
    {
        // Reserve room for the bounded lineup file in the combined disk budget.
        private const int MaximumLineupBytes = 66000;
        private const int Budget = 30000000 - MaximumLineupBytes;
        private static readonly object FileGate = new object();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly string _lineupFile, _creativeFolder;
        private readonly int _budget;
        private bool _readable = true;

        internal ShardPilotPromotionsCache(string directory, int creativeBudget = Budget)
        {
            var folder = Path.Combine(directory, "promotions");
            (_lineupFile, _creativeFolder, _budget) = (Path.Combine(folder, "lineup"), Path.Combine(folder, "media"), creativeBudget);
        }

        internal static string ScopeKey(params string[] values) => ShardPilotPromotionsLineupWire.Hash(
            Utf8.GetBytes(string.Join("\u001f", values)));

        internal ShardPilotPromotionsSnapshot Load(string scope, string store)
        {
            lock (FileGate)
            {
                if (!_readable) return null;
                try
                {
                    var bytes = ReadFile(_lineupFile, MaximumLineupBytes, FileAccess.ReadWrite);
                    if (bytes.Length > MaximumLineupBytes) { Clear(); return null; }
                    var lines = Utf8.GetString(bytes).Split(new[] { '\n' }, 4);
                    if (lines.Length == 4 && lines[0] == scope &&
                        long.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) &&
                        ticks > 0 && ticks <= DateTime.MaxValue.Ticks &&
                        ShardPilotPromotionsLineupWire.TryLineup(lines[3], store, out var document) &&
                        ShardPilotPromotionsLineupWire.MatchesTag(lines[3], lines[2]))
                        return new ShardPilotPromotionsSnapshot(new ShardPilotPromotionsLineupResult(lines[3], lines[2]),
                            new DateTimeOffset(ticks, TimeSpan.Zero), document);
                }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
                catch (Exception error) when (IsStorageError(error) || error is DecoderFallbackException) { }
                Clear();
                return null;
            }
        }

        internal void Store(string scope, ShardPilotPromotionsSnapshot snapshot)
        {
            lock (FileGate)
            {
                try
                {
                    var record = string.Join("\n", scope, snapshot.FetchedAt.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture),
                        snapshot.Result.ETag, snapshot.Result.Body);
                    var bytes = Utf8.GetBytes(record);
                    if (bytes.Length > MaximumLineupBytes) { Clear(); return; }
                    Publish(_lineupFile, bytes);
                    _readable = true;
                }
                catch (Exception error) when (IsStorageError(error)) { Clear(); }
            }
        }

        internal void Clear()
        {
            lock (FileGate)
            {
                _readable = false;
                try { File.Delete(_lineupFile); _readable = true; }
                catch (Exception error) when (IsStorageError(error))
                {
                    try
                    {
                        using (var file = new FileStream(_lineupFile, FileMode.Truncate, FileAccess.Write)) file.Flush(true);
                        _readable = true;
                    }
                    catch (Exception fallback) when (IsStorageError(fallback)) { }
                }
            }
        }

        internal string TryCreative(string digest, int size)
        {
            if (!ShardPilotPromotionsLineupWire.IsDigest(digest) || size < 1 || size > 2097152) return null;
            lock (FileGate)
            {
                var file = Path.Combine(_creativeFolder, digest);
                try
                {
                    if (Valid(ReadFile(file, size), digest, size))
                    {
                        File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
                        return file;
                    }
                    File.Delete(file);
                }
                catch (Exception error) when (IsStorageError(error)) { }
                return null;
            }
        }

        internal string StoreCreative(string digest, int size, byte[] bytes)
        {
            if (size < 1 || size > 2097152 || size > _budget || !Valid(bytes, digest, size)) return null;
            lock (FileGate)
            {
                var file = Path.Combine(_creativeFolder, digest);
                try
                {
                    Directory.CreateDirectory(_creativeFolder);
                    var folder = new DirectoryInfo(_creativeFolder);
                    // Publish holds FileGate throughout a creative write. Only a previous
                    // interrupted write can leave a staging file with this exact name.
                    foreach (var item in folder.EnumerateFiles("*.tmp"))
                    {
                        var name = item.Name;
                        if (name.Length == 64 + 1 + 32 + 4 && name[64] == '.' &&
                            name.EndsWith(".tmp", StringComparison.Ordinal) &&
                            ShardPilotPromotionsLineupWire.IsDigest(name.Substring(0, 64)) &&
                            Guid.TryParseExact(name.Substring(65, 32), "N", out _))
                            item.Delete();
                    }
                    var files = folder.EnumerateFiles().Where(item =>
                        item.Name != digest && ShardPilotPromotionsLineupWire.IsDigest(item.Name))
                        .OrderBy(item => item.LastWriteTimeUtc).ThenBy(item => item.Name, StringComparer.Ordinal).ToArray();
                    var remaining = files.Sum(item => item.Length);
                    foreach (var item in files)
                    {
                        if (remaining + size <= _budget) break;
                        remaining -= item.Length;
                        item.Delete();
                    }
                    Publish(file, bytes);
                    File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
                    return file;
                }
                catch (Exception error) when (IsStorageError(error)) { return null; }
            }
        }

        private static bool Valid(byte[] bytes, string digest, int size) =>
            bytes != null && bytes.Length == size && ShardPilotPromotionsLineupWire.Hash(bytes) == digest;

        internal static byte[] ReadFile(string file, int limit, FileAccess access = FileAccess.Read)
        {
            using (var reader = new BinaryReader(new FileStream(file, FileMode.Open, access, FileShare.Read)))
                return reader.ReadBytes(limit + 1);
        }

        internal static void Publish(string file, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (!File.Exists(file)) File.Move(temp, file);
                else
                {
                    try { File.Replace(temp, file, null); }
                    catch (PlatformNotSupportedException) { File.Delete(file); File.Move(temp, file); }
                }
            }
            finally { File.Delete(temp); }
        }

        internal static bool IsStorageError(Exception error) => error is IOException || error is UnauthorizedAccessException ||
            error is NotSupportedException;
    }

    internal sealed class ShardPilotPromotionsMedia
    {
        private const int PrefetchLimit = 16;
        private readonly ShardPilotPromotionsCache _cache;
        private readonly Func<Uri, int, CancellationToken, Task<byte[]>> _download;
#if !UNITY_WEBGL || UNITY_EDITOR
        internal static readonly HttpClient Http = new HttpClient(new HttpClientHandler
        {
            UseCookies = false, AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        }) { Timeout = TimeSpan.FromSeconds(10) };
#endif

        internal ShardPilotPromotionsMedia(ShardPilotPromotionsCache cache,
            Func<Uri, int, CancellationToken, Task<byte[]>> download = null)
        {
            (_cache, _download) = (cache, download ?? Download);
        }

        internal async Task Prefetch(ShardPilotPromotionsSnapshot snapshot, Func<bool> current, CancellationToken stop)
        {
            var document = snapshot.Document;
            if ((string)document["delivery"] != "ready") return;
            var bases = Children(document, "delivery_bases");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rendition in Renditions(document))
            {
                if (!current() || stop.IsCancellationRequested || seen.Count == PrefetchLimit) return;
                var digest = (string)rendition["sha256"];
                var size = (int)(long)rendition["bytes"];
                if (!seen.Add(digest) || _cache.TryCreative(digest, size) != null) continue;
                foreach (string origin in bases)
                {
                    var bytes = await _download(new Uri(origin + digest), size, stop);
                    if (!current() || stop.IsCancellationRequested) return;
                    if (_cache.StoreCreative(digest, size, bytes) != null) break;
                }
            }
        }

        private static IEnumerable<Dictionary<string, object>> Renditions(Dictionary<string, object> document) =>
            from placement in Children(document, "placements").Cast<Dictionary<string, object>>()
            from entry in Children(placement, "entries").Cast<Dictionary<string, object>>()
            from variant in Children(entry, "variants").Cast<Dictionary<string, object>>()
            from rendition in Children(variant, "renditions").Cast<Dictionary<string, object>>()
            select rendition;

        private static List<object> Children(Dictionary<string, object> node, string key) => (List<object>)node[key];

#if UNITY_WEBGL && !UNITY_EDITOR
        private static async Task<byte[]> Download(Uri uri, int size, CancellationToken stop)
        {
            var (reply, bytes) = await ShardPilotPromotionsSender.Browser(uri.OriginalString, null, null, 10000, size, stop);
            return reply.StatusCode == 200 && bytes?.Length == size ? bytes : null;
        }
#else
        private static async Task<byte[]> Download(Uri uri, int size, CancellationToken stop)
        {
            try
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(10));
                    using (var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false))
                    {
                        if ((int)response.StatusCode != 200 || (response.Content.Headers.ContentLength.HasValue &&
                            response.Content.Headers.ContentLength.Value != size)) return null;
                        var bytes = await ReadBinary(response.Content, size, deadline.Token).ConfigureAwait(false);
                        return bytes?.Length == size ? bytes : null;
                    }
                }
            }
            catch (Exception error) when (error is HttpRequestException || error is IOException || error is OperationCanceledException)
            {
                return null;
            }
        }

        internal static async Task<byte[]> ReadBinary(HttpContent content, int limit, CancellationToken stop)
        {
            if (content == null) return Array.Empty<byte>();
            if (content.Headers.ContentLength > limit) return null;
            using (var stream = await content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                var bytes = new byte[limit + 1];
                var total = 0;
                while (total < bytes.Length)
                {
                    var count = await stream.ReadAsync(bytes, total, bytes.Length - total, stop).ConfigureAwait(false);
                    if (count == 0) break;
                    total += count;
                }
                if (total > limit) return null;
                Array.Resize(ref bytes, total);
                return bytes;
            }
        }
#endif
    }
}
