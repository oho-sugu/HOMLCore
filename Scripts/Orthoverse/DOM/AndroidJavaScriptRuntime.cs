#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Orthoverse.DOM
{
    internal sealed class AndroidJavaScriptRuntime : IHomlJavaScriptApiRuntime
    {
        internal const int MaxReplySize = 16 * 1024;
        private const int MaxRequests = 32;
        private const int MaxIdLength = 128;

        private const string Bootstrap = @"(() => {
    const stringify = JSON.stringify;
    const finite = Number.isFinite;
    const RealPromise = Promise;
    const ApiError = Error;
    let requests = [];
    let apiRequest = null;
    let pendingApi = null;
    let nextApiId = 0;
    const setPosition = (id, x, y, z) => {
        if (typeof id !== 'string' || id.length === 0 || id.length > 128 ||
            !finite(x) || !finite(y) || !finite(z) || requests.length >= 32) return false;
        requests[requests.length] = { id, x, y, z };
        return true;
    };
    const callApi = (name, payload = '') => new RealPromise((resolve, reject) => {
        if (pendingApi || typeof name !== 'string' || name.length === 0 || name.length > 64 ||
            typeof payload !== 'string' || payload.length > 1024) {
            reject(new ApiError('Invalid or overlapping HOML API call.'));
            return;
        }
        const id = ++nextApiId;
        pendingApi = { id, resolve, reject };
        apiRequest = { id, name, payload };
    });
    Object.defineProperty(globalThis, 'homl', { value: Object.freeze({ setPosition, callApi }) });
    Object.defineProperty(globalThis, '__homlDrain', { value: () => {
        const payload = stringify({ requests, apiRequest });
        requests = [];
        apiRequest = null;
        return payload;
    }});
    Object.defineProperty(globalThis, '__homlComplete', { value: ({ id, ok, value }) => {
        if (!pendingApi || pendingApi.id !== id) return;
        const completion = pendingApi;
        pendingApi = null;
        if (ok) completion.resolve(value);
        else completion.reject(new ApiError('HOML API call failed or was denied.'));
    }});
})();";
        private const string RunStart = "if (typeof start === 'function') start();\nglobalThis.__homlDrain();";
        private const string RunUpdate = "if (typeof update === 'function') update();\nglobalThis.__homlDrain();";

        private readonly AndroidJavaScriptSandbox sandbox;
        private Queue<string> startup;
        private AndroidJavaObject isolate;
        private HomlSetPosition setPosition;
        private HomlCallApi callApi;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private ApiReply apiReply;
        private bool apiPending;
        private string reply;
        private Exception fault;
        private bool pending;
        private bool disposed;

        internal AndroidJavaScriptRuntime(AndroidJavaScriptSandbox sandbox)
        {
            this.sandbox = sandbox;
        }

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition) =>
            Start(scripts, setPosition, null);

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition, HomlCallApi callApi)
        {
            if (disposed || isolate != null)
                throw new InvalidOperationException("The Android JavaScript runtime cannot be started.");

            isolate = sandbox.CreateIsolate();
            this.setPosition = setPosition;
            this.callApi = callApi;
            startup = new Queue<string>(scripts.Count + 1);
            startup.Enqueue(Bootstrap);
            foreach (var script in scripts)
                startup.Enqueue(script);
        }

        public void Tick()
        {
            if (disposed)
                return;
            if (fault != null)
                throw new InvalidOperationException("Android JavaScript evaluation failed.", fault);
            if (pending)
                return;

            ApplyReply();
            if (disposed)
                return;

            if (apiReply != null)
            {
                var completion = JsonUtility.ToJson(apiReply);
                apiReply = null;
                Evaluate("globalThis.__homlComplete(" + completion + ");", false).Forget();
            }
            else if (startup == null)
                Evaluate(RunUpdate, true).Forget();
            else if (startup.Count > 0)
                Evaluate(startup.Dequeue() + "\n;void 0;", false).Forget();
            else
            {
                startup = null;
                Evaluate(RunStart, true).Forget();
            }
        }

        private async UniTask Evaluate(string source, bool readReply)
        {
            pending = true;
            try
            {
                using var future = isolate.Call<AndroidJavaObject>("evaluateJavaScriptAsync", source);
                var elapsed = Stopwatch.StartNew();
                while (!disposed && !future.Call<bool>("isDone"))
                {
                    if (elapsed.ElapsedMilliseconds >= 1000)
                        throw new TimeoutException("Android JavaScript evaluation exceeded one second.");
                    await UniTask.Yield();
                }

                if (disposed)
                    return;

                using var result = future.Call<AndroidJavaObject>("get");
                if (readReply)
                    reply = result.Call<string>("toString");
            }
            catch (Exception error)
            {
                if (!disposed)
                {
                    fault = error;
                    CloseIsolate();
                }
            }
            finally
            {
                pending = false;
            }
        }

        private void ApplyReply()
        {
            var payload = reply;
            reply = null;
            if (string.IsNullOrEmpty(payload))
                return;
            if (payload.Length > MaxReplySize)
                throw new FormatException("Android JavaScript reply exceeds the document message limit.");

            var batch = JsonUtility.FromJson<CommandBatch>(payload);
            if (batch?.requests == null || batch.requests.Length > MaxRequests)
                throw new FormatException("Invalid Android JavaScript command batch.");

            foreach (var command in batch.requests)
            {
                if (disposed)
                    return;
                if (command != null && !string.IsNullOrEmpty(command.id) && command.id.Length <= MaxIdLength)
                    setPosition(command.id, command.x, command.y, command.z);
            }

            if (!disposed && !apiPending && apiReply == null && batch.apiRequest != null)
                DispatchApi(batch.apiRequest).Forget();
        }

        private async UniTask DispatchApi(ApiRequest request)
        {
            apiPending = true;
            var completion = new ApiReply { id = request.id };
            try
            {
                if (callApi != null && request.id > 0 &&
                    !string.IsNullOrEmpty(request.name) && request.name.Length <= 64 &&
                    request.payload != null && request.payload.Length <= 1024)
                {
                    var value = await callApi(request.name, request.payload, lifetime.Token);
                    if (value != null && value.Length <= 4096)
                    {
                        completion.ok = true;
                        completion.value = value;
                    }
                }
            }
            catch (Exception)
            {
                // The script receives a generic rejection. Host exceptions can contain credentials.
            }

            await UniTask.SwitchToMainThread();
            if (!disposed)
                apiReply = completion;
            apiPending = false;
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            startup = null;
            setPosition = null;
            callApi = null;
            reply = null;
            apiReply = null;
            fault = null;
            try
            {
                lifetime.Cancel();
            }
            finally
            {
                lifetime.Dispose();
                CloseIsolate();
            }
        }

        private void CloseIsolate()
        {
            var resource = isolate;
            isolate = null;
            AndroidJavaScriptSandbox.Close(resource);
        }

        [Serializable]
        private sealed class CommandBatch
        {
            public PositionCommand[] requests = null;
            public ApiRequest apiRequest = null;
        }

        [Serializable]
        private sealed class ApiRequest
        {
            public int id = 0;
            public string name = null;
            public string payload = null;
        }

        [Serializable]
        private sealed class ApiReply
        {
            public int id;
            public bool ok;
            public string value = "";
        }

        [Serializable]
        private sealed class PositionCommand
        {
            public string id = null;
            public float x = float.NaN;
            public float y = float.NaN;
            public float z = float.NaN;
        }
    }
}
#endif
