using System;
using System.Collections.Generic;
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

        private delegate void Completion(int id, int status, IntPtr tag, int tagSize, int retry, IntPtr body, int size);
        private static readonly Completion OnComplete = Complete;
        private static readonly Dictionary<int, Pending> Requests = new Dictionary<int, Pending>();
        private static int nextId;

        private sealed class Pending
        {
            internal readonly int Limit;
            internal readonly TaskCompletionSource<(ShardPilotHttpResponse, byte[])> Result =
                new TaskCompletionSource<(ShardPilotHttpResponse, byte[])>(TaskCreationOptions.RunContinuationsAsynchronously);

            internal Pending(int limit) { Limit = limit; }
        }

        internal static async Task<(ShardPilotHttpResponse Reply, byte[] Bytes)> Browser(string url, string bearer,
            string etag, int timeout, int limit, CancellationToken stop)
        {
            if (stop.IsCancellationRequested) return (new ShardPilotHttpResponse { TransportError = true }, null);
            // The WebGL player dispatches both the fetch and its callback on the main thread.
            int id;
            do { id = unchecked(++nextId); } while (Requests.ContainsKey(id));
            var pending = new Pending(limit);
            Requests.Add(id, pending);
            try
            {
                ShardPilotPromoStart(url, bearer ?? "", etag ?? "", timeout, limit, id, OnComplete);
                using (stop.Register(() => ShardPilotPromoStop(id)))
                    return await pending.Result.Task;
            }
            finally { Requests.Remove(id); }
        }

        [AOT.MonoPInvokeCallback(typeof(Completion))]
        private static void Complete(int id, int status, IntPtr tag, int tagSize, int retry, IntPtr body, int size)
        {
            if (!Requests.TryGetValue(id, out var pending)) return;
            var reply = new ShardPilotHttpResponse { TransportError = true };
            byte[] bytes = null;
            try
            {
                // The browser owns both pointers only for the duration of this callback.
                if (status == 0 || tagSize < 0 || tagSize > 128 || size < 0 || size > pending.Limit) return;
                bytes = new byte[size];
                if (size != 0) Marshal.Copy(body, bytes, 0, size);
                reply.ETag = tagSize == 0 ? "" : Marshal.PtrToStringAnsi(tag, tagSize);
                reply.RetryAfterSeconds = retry;
                reply.StatusCode = status;
                reply.TransportError = false;
            }
            catch (Exception) { bytes = null; }
            finally { pending.Result.TrySetResult((reply, bytes)); }
        }

        [DllImport("__Internal")] private static extern void ShardPilotPromoStart(string url, string bearer,
            string etag, int timeout, int limit, int id, Completion callback);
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
