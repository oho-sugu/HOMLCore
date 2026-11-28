#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Orthoverse.DOM
{
    internal sealed class AndroidJavaScriptRuntime : IHomlJavaScriptRuntime
    {
        internal const int MaxReplySize = 16 * 1024;
        private const int MaxRequests = 32;
        private const int MaxIdLength = 128;

        private const string Bootstrap = @"(() => {
    const stringify = JSON.stringify;
    const finite = Number.isFinite;
    let requests = [];
    const setPosition = (id, x, y, z) => {
        if (typeof id !== 'string' || id.length === 0 || id.length > 128 ||
            !finite(x) || !finite(y) || !finite(z) || requests.length >= 32) return false;
        requests[requests.length] = { id, x, y, z };
        return true;
    };
    Object.defineProperty(globalThis, 'homl', { value: Object.freeze({ setPosition }) });
    Object.defineProperty(globalThis, '__homlDrain', { value: () => {
        const payload = stringify({ requests });
        requests = [];
        return payload;
    }});
})();";
        private const string RunStart = "if (typeof start === 'function') start();\nglobalThis.__homlDrain();";
        private const string RunUpdate = "if (typeof update === 'function') update();\nglobalThis.__homlDrain();";

        private readonly AndroidJavaScriptSandbox sandbox;
        private Queue<string> startup;
        private AndroidJavaObject isolate;
        private HomlSetPosition setPosition;
        private string reply;
        private Exception fault;
        private bool pending;
        private bool disposed;

        internal AndroidJavaScriptRuntime(AndroidJavaScriptSandbox sandbox)
        {
            this.sandbox = sandbox;
        }

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition)
        {
            if (disposed || isolate != null)
                throw new InvalidOperationException("The Android JavaScript runtime cannot be started.");

            isolate = sandbox.CreateIsolate();
            this.setPosition = setPosition;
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

            if (startup == null)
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

            var batch = JsonUtility.FromJson<PositionBatch>(payload)?.requests;
            if (batch == null || batch.Length > MaxRequests)
                throw new FormatException("Invalid Android JavaScript position batch.");

            foreach (var command in batch)
            {
                if (disposed)
                    return;
                if (command != null && !string.IsNullOrEmpty(command.id) && command.id.Length <= MaxIdLength)
                    setPosition(command.id, command.x, command.y, command.z);
            }
        }

        public void Dispose()
        {
            disposed = true;
            startup = null;
            setPosition = null;
            reply = null;
            fault = null;
            CloseIsolate();
        }

        private void CloseIsolate()
        {
            var resource = isolate;
            isolate = null;
            AndroidJavaScriptSandbox.Close(resource);
        }

        [Serializable]
        private sealed class PositionBatch
        {
            public PositionCommand[] requests = null;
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
