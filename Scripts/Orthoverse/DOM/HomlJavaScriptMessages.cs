using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Orthoverse.DOM
{
    internal sealed class HomlJavaScriptMessages : IDisposable
    {
        internal const int MaxReplySize = 16 * 1024;
        private const int MaxRequests = 32;
        private const int MaxIdLength = 128;

        internal const string Bootstrap = @"(() => {
    const stringify = JSON.stringify;
    const finite = Number.isFinite;
    const RealPromise = Promise;
    const ApiError = Error;
    let requests = [];
    let apiRequest = null;
    let pendingApi = null;
    let nextApiId = 0;
    const canQueue = id => typeof id === 'string' && id.length > 0 && id.length <= 128 &&
        requests.length < 32;
    const setPosition = (id, x, y, z) => {
        if (!canQueue(id) || !finite(x) || !finite(y) || !finite(z)) return false;
        requests[requests.length] = { id, operation: 'position', x, y, z };
        return true;
    };
    const setVisible = (id, visible) => {
        if (!canQueue(id) || typeof visible !== 'boolean') return false;
        requests[requests.length] = { id, operation: visible ? 'show' : 'hide' };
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
    Object.defineProperty(globalThis, 'homl', { value: Object.freeze({ setPosition, setVisible, callApi }) });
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
        internal const string RunStart = "if (typeof start === 'function') start();\nglobalThis.__homlDrain();";
        internal const string RunUpdate = "if (typeof update === 'function') update();\nglobalThis.__homlDrain();";

        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly HomlSetPosition setPosition;
        private readonly HomlSetVisible setVisible;
        private readonly HomlCallApi callApi;
        private ApiReply apiReply;
        private bool apiPending;
        private bool disposed;

        internal HomlJavaScriptMessages(HomlSetPosition setPosition, HomlCallApi callApi,
            HomlSetVisible setVisible)
        {
            this.setPosition = setPosition ?? throw new ArgumentNullException(nameof(setPosition));
            this.setVisible = setVisible;
            this.callApi = callApi;
        }

        internal string TakeCompletion()
        {
            if (apiReply == null)
                return null;

            var completion = JsonUtility.ToJson(apiReply);
            apiReply = null;
            return "globalThis.__homlComplete(" + completion + ");";
        }

        internal void ApplyReply(string payload)
        {
            if (disposed || string.IsNullOrEmpty(payload))
                return;
            if (payload.Length > MaxReplySize)
                throw new FormatException("JavaScript reply exceeds the document message limit.");

            var batch = JsonUtility.FromJson<CommandBatch>(payload);
            if (batch?.requests == null || batch.requests.Length > MaxRequests)
                throw new FormatException("Invalid JavaScript command batch.");

            foreach (var command in batch.requests)
            {
                if (disposed)
                    return;
                if (command == null || string.IsNullOrEmpty(command.id) || command.id.Length > MaxIdLength)
                    continue;

                switch (command.operation)
                {
                    case "position":
                        setPosition(command.id, command.x, command.y, command.z);
                        break;
                    case "show":
                        setVisible?.Invoke(command.id, true);
                        break;
                    case "hide":
                        setVisible?.Invoke(command.id, false);
                        break;
                }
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
            apiReply = null;
            try
            {
                lifetime.Cancel();
            }
            finally
            {
                lifetime.Dispose();
            }
        }

        [Serializable]
        private sealed class CommandBatch
        {
            public SceneCommand[] requests = null;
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
        private sealed class SceneCommand
        {
            public string id = null;
            public string operation = null;
            public float x = float.NaN;
            public float y = float.NaN;
            public float z = float.NaN;
        }
    }
}
