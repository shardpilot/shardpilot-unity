using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ShardPilot
{
    internal sealed partial class ShardPilotUnityWebRequestTransport
    {
        // Other platforms keep the frame transport. A pause changes only
        // the last HTTP hop, never batch construction, consent or replay.
        internal Func<ShardPilotTransportRequest, byte[], bool, string[]> PausePost
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            = PostToMobile
#endif
            ;

        private async Task<ShardPilotBatchResult> PublishOnPause(ShardPilotTransportRequest request,
            TaskCompletionSource<ShardPilotBatchResult> completion, CancellationToken token)
        {
            // Drive the very same compression/fallback policy without waiting
            // for the Unity coroutine scheduler to advance another frame.
            using (var attempts = Publish(request, _compression, completion, token,
                (compress, attempt) => SendOnPause(request, compress, attempt, token)))
            {
                while (attempts.MoveNext()) await attempts.Current.ConfigureAwait(false);
            }
            return await completion.Task.ConfigureAwait(false);
        }

        private async Task SendOnPause(ShardPilotTransportRequest request, bool compress,
            ShardPilotPublishAttempt attempt, CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                if (request.BeforeSend != null)
                {
                    do
                    {
                        token.ThrowIfCancellationRequested();
                        if (!await request.BeforeSend().ConfigureAwait(false))
                        {
                            attempt.Result = new ShardPilotBatchResult();
                            return;
                        }
                    } while (request.BeforeSendStillCurrent != null && !request.BeforeSendStillCurrent());
                }
                var body = Encoding.UTF8.GetBytes(request.Payload);
                if (compress && ShardPilotRequestCompression.TryCompress(body, out var compressed))
                {
                    attempt.Compressed = true;
                    body = compressed;
                }
                token.ThrowIfCancellationRequested();
                if (request.StillPermitted != null && !request.StillPermitted())
                {
                    attempt.Canceled = true;
                    return;
                }
                var previouslyUnsent = request.DefinitelyNotDelivered;
                request.DefinitelyNotDelivered = false;
                string[] reply;
                try { reply = PausePost(request, body, attempt.Compressed); }
                catch { reply = null; }
                if (reply == null || reply.Length != 3 || !int.TryParse(reply[0], out var status) || status <= 0)
                {
                    attempt.Error = new ShardPilotTransportException("shardpilot ingest connection failed", true);
                    return;
                }
                if (status < 200 || status >= 300)
                {
                    if (previouslyUnsent && status >= 400 && status < 500) request.DefinitelyNotDelivered = true;
                    attempt.Error = BuildStatusException(status, reply[1], reply[2]);
                    return;
                }
                attempt.Result = ParseBatchResponse(reply[2]);
            }
            catch (OperationCanceledException) { attempt.Canceled = true; }
            catch (Exception ex) { attempt.Error = ex; }
        }

#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
        private static string[] PostToMobile(ShardPilotTransportRequest request, byte[] body, bool gzip)
        {
            var timeout = Math.Max(1, (int)Math.Ceiling(request.Timeout.TotalMilliseconds));
#if UNITY_ANDROID
            if (UnityEngine.AndroidJNI.AttachCurrentThread() != 0) return null;
            try
            {
                using var bridge = new UnityEngine.AndroidJavaClass("com.shardpilot.unity.ShardPilotPausePost");
                var bytes = new sbyte[body.Length];
                Buffer.BlockCopy(body, 0, bytes, 0, bytes.Length);
                return bridge.CallStatic<string[]>("send", request.Endpoint, request.ApiKey,
                    ShardPilotSdkIdentity.HeaderValue, bytes, gzip, timeout);
            }
            finally { UnityEngine.AndroidJNI.DetachCurrentThread(); }
#else
            var result = ShardPilotPausePost(request.Endpoint, request.ApiKey, ShardPilotSdkIdentity.HeaderValue,
                body, body.Length, gzip ? 1 : 0, timeout);
            return result?.Split(new[] { '\n' }, 3);
#endif
        }
#endif
#if UNITY_IOS && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern string ShardPilotPausePost(string url, string bearer, string identity,
            byte[] body, int size, int gzip, int timeoutMs);
#endif
    }
}
