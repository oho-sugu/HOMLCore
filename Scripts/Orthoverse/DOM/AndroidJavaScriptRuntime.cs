#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;
using static Orthoverse.DOM.HomlJavaScriptMessages;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Orthoverse.DOM
{
    internal sealed class AndroidJavaScriptRuntime : IHomlJavaScriptSceneRuntime, IHomlJavaScriptClickRuntime
    {
        private readonly AndroidJavaScriptSandbox sandbox;
        private IReadOnlyList<string> startup;
        private int nextScript = -1;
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
            HomlCallApi callApi, HomlSetVisible setVisible, Func<string, bool> authorizeApiDelivery = null)
        {
            if (disposed || isolate != null)
                throw new InvalidOperationException("The Android JavaScript runtime cannot be started.");

            isolate = sandbox.CreateIsolate();
            messages = new HomlJavaScriptMessages(setPosition, callApi, setVisible, authorizeApiDelivery);
            startup = scripts;
        }

        public bool TryQueueClick(string entityId, Func<bool> canDeliver) => messages?.TryQueueClick(entityId, canDeliver) == true;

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
            if (disposed)
                return;
            if (completion != null)
                Evaluate(completion, false).Forget();
            else if (startup == null)
            {
                var update = messages.TakeUpdate();
                if (!disposed)
                    Evaluate(update, true).Forget();
            }
            else if (nextScript < 0)
            {
                nextScript = 0;
                Evaluate(Bootstrap, false).Forget();
            }
            else if (nextScript < startup.Count)
                Evaluate(startup[nextScript++] + "\n;void 0;", false).Forget();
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
                var started = Stopwatch.GetTimestamp();
                while (!disposed && !future.Call<bool>("isDone"))
                {
                    if (Stopwatch.GetTimestamp() - started >= Stopwatch.Frequency)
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
