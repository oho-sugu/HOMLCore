#if UNITY_IOS && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using AOT;
using Cysharp.Threading.Tasks;
using Orthoverse.DOM;
using UnityEngine;

namespace Orthoverse.Samples
{
    /// <summary>Experimental transport using one native WebKit host per document.</summary>
    public sealed class IosWorkerTransport : IHomlJavaScriptWorkerTransport
    {
        private const string DocumentId = "document";
        private static readonly Dictionary<int, UniTaskCompletionSource<string>> Requests =
            new Dictionary<int, UniTaskCompletionSource<string>>();
        private static readonly NativeReply Reply = Receive;
        private static int nextRequest;
        private IntPtr host;
        private int pendingRequest;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();

        public IosWorkerTransport(string bundledLauncherHtml)
        {
            if (bundledLauncherHtml == null)
                throw new ArgumentNullException(nameof(bundledLauncherHtml));
            host = HomlWorkerHostCreate(bundledLauncherHtml);
            if (host == IntPtr.Zero)
                throw new InvalidOperationException("Could not create the iOS worker host.");
        }

        public async UniTask Initialize(string bootstrap, IReadOnlyList<string> scripts, CancellationToken token)
        {
            var source = new string[scripts.Count];
            for (int i = 0; i < source.Length; i++)
                source[i] = scripts[i];

            var request = new OpenRequest { id = DocumentId, bootstrap = bootstrap, scripts = source };
            await Send(JsonUtility.ToJson(request), token);
        }

        public UniTask<string> Evaluate(string command, string clickTarget, string apiReplyJson,
            CancellationToken token)
        {
            var message = new Evaluation { type = command, click = clickTarget };
            if (apiReplyJson != null)
                message.reply = JsonUtility.FromJson<ApiReply>(apiReplyJson);

            return Send(JsonUtility.ToJson(new EvaluationRequest { id = DocumentId, command = message }), token);
        }

        private async UniTask<string> Send(string json, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (host == IntPtr.Zero || pendingRequest != 0)
                throw new InvalidOperationException("The iOS worker transport is unavailable.");

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            using var timer = deadline.CancelAfterSlim(TimeSpan.FromSeconds(15), DelayType.Realtime);
            var completion = new UniTaskCompletionSource<string>();
            var id = checked(++nextRequest);
            pendingRequest = id;
            Requests.Add(id, completion);
            try
            {
                HomlWorkerHostRequest(host, id, json, Reply);
                return await completion.Task.AttachExternalCancellation(deadline.Token);
            }
            finally
            {
                await UniTask.SwitchToMainThread();
                Requests.Remove(id);
                pendingRequest = 0;
            }
        }

        [MonoPInvokeCallback(typeof(NativeReply))]
        private static void Receive(int id, int succeeded, IntPtr bytes)
        {
            if (!Requests.TryGetValue(id, out var request))
                return;

            var message = bytes == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(bytes);
            if (succeeded != 0 && message != null)
                request.TrySetResult(message);
            else
                request.TrySetException(new InvalidOperationException(string.IsNullOrEmpty(message)
                    ? "The iOS worker request failed."
                    : "The iOS worker request failed: " + message));
        }

        public void Dispose()
        {
            var handle = host;
            host = IntPtr.Zero;
            if (handle == IntPtr.Zero)
                return;

            try
            {
                lifetime.Cancel();
            }
            finally
            {
                lifetime.Dispose();
                HomlWorkerHostRelease(handle);
            }
        }

        [Serializable]
        private sealed class OpenRequest
        {
            public string operation = "open";
            public string id;
            public string bootstrap;
            public string[] scripts;
            public int timeoutMilliseconds = 1000;
        }

        [Serializable]
        private sealed class EvaluationRequest
        {
            public string operation = "evaluate";
            public string id;
            public Evaluation command;
        }

        [Serializable]
        private sealed class Evaluation
        {
            public string type;
            public string click;
            public ApiReply reply;
        }

        [Serializable]
        private sealed class ApiReply
        {
            public int id;
            public bool ok;
            public string value;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NativeReply(int id, int succeeded, IntPtr bytes);

        [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr HomlWorkerHostCreate([MarshalAs(UnmanagedType.LPUTF8Str)] string html);

        [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
        private static extern void HomlWorkerHostRelease(IntPtr handle);

        [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
        private static extern void HomlWorkerHostRequest(IntPtr handle, int requestId,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string json, NativeReply reply);
    }
}
#endif
