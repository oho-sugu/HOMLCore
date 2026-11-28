#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;
using static Orthoverse.DOM.HomlJavaScriptMessages;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Orthoverse.DOM
{
    internal sealed class AndroidJavaScriptRuntime : IHomlJavaScriptSceneRuntime
    {
        private readonly AndroidJavaScriptSandbox sandbox;
        private Queue<string> startup;
        private AndroidJavaObject isolate;
        private HomlJavaScriptMessages messages;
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

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition, HomlCallApi callApi) =>
            Start(scripts, setPosition, callApi, null);

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition,
            HomlCallApi callApi, HomlSetVisible setVisible)
        {
            if (disposed || isolate != null)
                throw new InvalidOperationException("The Android JavaScript runtime cannot be started.");

            isolate = sandbox.CreateIsolate();
            messages = new HomlJavaScriptMessages(setPosition, callApi, setVisible);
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

            var payload = reply;
            reply = null;
            messages.ApplyReply(payload);
            if (disposed)
                return;

            var completion = messages.TakeCompletion();
            if (completion != null)
                Evaluate(completion, false).Forget();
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

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            startup = null;
            reply = null;
            fault = null;
            try
            {
                messages?.Dispose();
            }
            finally
            {
                messages = null;
                CloseIsolate();
            }
        }

        private void CloseIsolate()
        {
            var resource = isolate;
            isolate = null;
            AndroidJavaScriptSandbox.Close(resource);
        }
    }
}
#endif
