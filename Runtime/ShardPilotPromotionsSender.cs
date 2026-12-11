using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ShardPilot
{
    internal sealed class ShardPilotPromotionsSender : IShardPilotPromotionsLineupSender
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private const int Limit = 65536;

        internal static bool PreservesTarget(string address, out Uri uri)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out uri) || uri.Scheme != "https") return false;
            var path = address.IndexOf('/', "https://".Length);
            return path >= 0 && string.Equals(uri.PathAndQuery, address.Substring(path), StringComparison.Ordinal);
        }

        public async void Send(ShardPilotHttpRequest request, Action<ShardPilotHttpResponse> complete)
        {
            ShardPilotHttpResponse result;
            try { result = await Get(request); }
            catch { result = new ShardPilotHttpResponse { TransportError = true }; }
            try { complete?.Invoke(result); } catch { }
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private static async Task<ShardPilotHttpResponse> Get(ShardPilotHttpRequest request)
        {
            if (!ShardPilotUnityHttpRequestSender.BeforeSendGateAllows(request)) return new ShardPilotHttpResponse { TransportError = true };
            var etag = request.Headers != null && request.Headers.TryGetValue("If-None-Match", out var tag) ? tag : null;
            var (reply, bytes) = await Browser(request.Url, request.Bearer, etag, (int)request.Timeout.TotalMilliseconds, Limit, CancellationToken.None);
            try { if (bytes != null) reply.Body = Utf8.GetString(bytes); }
            catch (DecoderFallbackException) { reply.TransportError = true; }
            return reply;
        }

        internal static async Task<(ShardPilotHttpResponse Reply, byte[] Bytes)> Browser(string url, string bearer,
            string etag, int timeout, int limit, CancellationToken stop)
        {
            var result = new ShardPilotHttpResponse { TransportError = true };
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var id = ShardPilotPromoStart(url, bearer ?? "", etag ?? "", timeout, limit);
            try
            {
                var buffer = new byte[limit + 180];
                while (!stop.IsCancellationRequested && timer.ElapsedMilliseconds <= (long)timeout + 250)
                {
                    var count = ShardPilotPromoRead(id, buffer, buffer.Length);
                    if (count < 0) break;
                    if (count == 0) { await Task.Yield(); continue; }
                    var end = -1;
                    for (var i = 0; i != 3; i++)
                    {
                        end = Array.IndexOf(buffer, (byte)'\n', end + 1, count - end - 1);
                        if (end < 0) break;
                    }
                    if (end < 0) break;
                    var fields = Encoding.ASCII.GetString(buffer, 0, end).Split('\n');
                    if (fields.Length != 3 || !int.TryParse(fields[0], out var status)) break;
                    result.StatusCode = status;
                    result.ETag = fields[1];
                    result.TransportError = status == 0;
                    if (int.TryParse(fields[2], out var retry) && retry > 0) result.RetryAfterSeconds = retry;
                    var bytes = new byte[count - end - 1];
                    Buffer.BlockCopy(buffer, end + 1, bytes, 0, bytes.Length);
                    return (result, bytes);
                }
            }
            finally { ShardPilotPromoStop(id); }
            return (result, null);
        }

        [DllImport("__Internal")] private static extern int ShardPilotPromoStart(string url, string bearer, string etag, int timeout, int limit);
        [DllImport("__Internal")] private static extern int ShardPilotPromoRead(int id, [Out] byte[] data, int capacity);
        [DllImport("__Internal")] private static extern void ShardPilotPromoStop(int id);
#else
        private static async Task<ShardPilotHttpResponse> Get(ShardPilotHttpRequest request)
        {
            var result = new ShardPilotHttpResponse { TransportError = true };
            if (!PreservesTarget(request.Url, out var uri) || !ShardPilotUnityHttpRequestSender.BeforeSendGateAllows(request))
                return result;
            try
            {
                using (var deadline = new CancellationTokenSource(request.Timeout))
                using (var message = new HttpRequestMessage(HttpMethod.Get, uri))
                {
                    message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + request.Bearer);
                    if (request.Headers?.TryGetValue("If-None-Match", out var etag) == true)
                        message.Headers.TryAddWithoutValidation("If-None-Match", etag);
                    using (var response = await ShardPilotPromotionsMedia.Http.SendAsync(message,
                        HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false))
                    {
                        result.StatusCode = (int)response.StatusCode;
                        if (response.Headers.TryGetValues("ETag", out var validators))
                        {
                            var values = validators.Take(2).ToArray();
                            if (values.Length == 1) result.ETag = values[0];
                        }
                        var seconds = response.Headers.RetryAfter?.Delta?.TotalSeconds;
                        if (seconds >= 1 && seconds <= int.MaxValue) result.RetryAfterSeconds = (int)seconds.Value;
                        var bytes = await ShardPilotPromotionsMedia.ReadBinary(response.Content, Limit, deadline.Token).ConfigureAwait(false);
                        if (bytes == null) return result;
                        result.Body = Utf8.GetString(bytes);
                        result.TransportError = false;
                    }
                }
            }
            catch (Exception error) when (error is HttpRequestException || error is IOException ||
                error is OperationCanceledException || error is ArgumentException) { }
            return result;
        }
#endif
    }
}
