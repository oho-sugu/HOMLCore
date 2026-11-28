using System;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;

namespace Orthoverse.DOM
{
    internal sealed class HomlJavaScriptMessages : IDisposable
    {
        internal const int MaxReplySize = 16 * 1024;
        private const int MaxRequests = 32;
        private const int MaxIdLength = 128;
        private static readonly ProfilerMarker ApplyReplyMarker = new ProfilerMarker("HOML.JavaScript.ApplyReply");

        internal const string Bootstrap = @"(() => {
    const stringify = JSON.stringify;
    const join = Function.call.bind(Array.prototype.join);
    const charCodeAt = Function.call.bind(String.prototype.charCodeAt);
    const finite = Number.isFinite;
    const RealPromise = Promise;
    const ApiError = Error;
    const requests = [];
    let requestBytes = 0;
    let apiRequest = null;
    let pendingApi = null;
    let nextApiId = 0;
    const canQueue = id => typeof id === 'string' && id.length > 0 && id.length <= 128 &&
        requests.length < 32;
    const queue = command => {
        const json = stringify(command);
        let bytes = 1;
        for (let i = 0; i < json.length; i++) {
            const code = charCodeAt(json, i);
            bytes += code < 128 ? 1 : code < 2048 ? 2 : 3;
        }
        // Leave room for the envelope and a maximally escaped API request.
        if (requestBytes + bytes > 9728) return false;
        requests[requests.length] = json;
        requestBytes += bytes;
        return true;
    };
    const setPosition = (id, x, y, z) => {
        if (!canQueue(id) || !finite(x) || !finite(y) || !finite(z)) return false;
        return queue({ __proto__: null, id, operation: 'position', x, y, z });
    };
    const setVisible = (id, visible) => {
        if (!canQueue(id) || typeof visible !== 'boolean') return false;
        return queue({ __proto__: null, id, operation: visible ? 'show' : 'hide' });
    };
    const callApi = (name, payload = '') => new RealPromise((resolve, reject) => {
        if (pendingApi || typeof name !== 'string' || name.length === 0 || name.length > 64 ||
            typeof payload !== 'string' || payload.length > 1024) {
            reject(new ApiError('Invalid or overlapping HOML API call.'));
            return;
        }
        const id = ++nextApiId;
        pendingApi = { id, resolve, reject };
        apiRequest = stringify({ __proto__: null, id, name, payload });
    });
    Object.defineProperty(globalThis, 'homl', { value: Object.freeze({ setPosition, setVisible, callApi }) });
    Object.defineProperty(globalThis, '__homlDrain', { value: () => {
        if (requests.length === 0 && apiRequest === null) return '';
        const payload = '{""requests"":[' + join(requests, ',') + '],""apiRequest"":' +
            apiRequest + '}';
        requests.length = 0;
        requestBytes = 0;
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

        private CancellationTokenSource lifetime;
        private readonly HomlSetPosition setPosition;
        private readonly HomlSetVisible setVisible;
        private readonly HomlCallApi callApi;
        private readonly Func<string, bool> authorizeApiDelivery;
        private ApiReply apiReply;
        private string clickTarget;
        private Func<bool> canDeliverClick;
        private bool apiPending;
        private bool disposed;

        internal HomlJavaScriptMessages(HomlSetPosition setPosition, HomlCallApi callApi,
            HomlSetVisible setVisible, Func<string, bool> authorizeApiDelivery)
        {
            this.setPosition = setPosition ?? throw new ArgumentNullException(nameof(setPosition));
            this.setVisible = setVisible;
            this.callApi = callApi;
            this.authorizeApiDelivery = authorizeApiDelivery;
        }

        internal bool TryQueueClick(string entityId, Func<bool> canDeliver)
        {
            if (disposed || clickTarget != null || canDeliver == null ||
                string.IsNullOrEmpty(entityId) || entityId.Length > MaxIdLength)
                return false;
            clickTarget = entityId;
            canDeliverClick = canDeliver;
            return true;
        }

        internal string TakeClickTarget()
        {
            if (clickTarget == null)
                return null;

            var target = clickTarget;
            var canDeliver = canDeliverClick;
            clickTarget = null;
            canDeliverClick = null;
            return canDeliver() && !disposed ? target : null;
        }

        internal string TakeUpdate()
        {
            var target = TakeClickTarget();
            if (target == null)
                return RunUpdate;

            var click = JsonUtility.ToJson(new ClickEvent { id = target });
            return "if (typeof onClick === 'function') onClick((" + click + ").id);\n" + RunUpdate;
        }

        [Serializable]
        private sealed class ClickEvent
        {
            public string id;
        }

        internal string TakeCompletion()
        {
            var completion = TakeCompletionJson();
            return completion == null ? null : "globalThis.__homlComplete(" + completion + ");";
        }

        internal string TakeCompletionJson()
        {
            if (apiReply == null)
                return null;

            var reply = apiReply;
            apiReply = null;
            if (reply.ok && authorizeApiDelivery != null)
            {
                try
                {
                    reply.ok = authorizeApiDelivery(reply.operation);
                }
                catch (Exception)
                {
                    reply.ok = false;
                }
                if (!reply.ok)
                    reply.value = "";
            }

            return disposed ? null : JsonUtility.ToJson(reply);
        }

        internal void ApplyReply(string payload)
        {
            if (disposed || string.IsNullOrEmpty(payload))
                return;
            using var sample = ApplyReplyMarker.Auto();
            if (payload.Length > MaxReplySize || Encoding.UTF8.GetByteCount(payload) > MaxReplySize)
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
            var completion = new ApiReply { id = request.id, operation = request.name };
            try
            {
                if (callApi != null && request.id > 0 &&
                    !string.IsNullOrEmpty(request.name) && request.name.Length <= 64 &&
                    request.payload != null && request.payload.Length <= 1024)
                {
                    lifetime ??= new CancellationTokenSource();
                    var token = lifetime.Token;
                    var value = await callApi(request.name, request.payload, token)
                        .AttachExternalCancellation(token);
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
            clickTarget = null;
            canDeliverClick = null;
            apiReply = null;
            try
            {
                lifetime?.Cancel();
            }
            finally
            {
                lifetime?.Dispose();
                lifetime = null;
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
            [NonSerialized] public string operation;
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
