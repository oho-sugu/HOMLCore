#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Orthoverse.DOM
{
    /// <summary>Owns the Android JavaScript sandbox process shared by the host's documents.</summary>
    /// <remarks>The host's Unity Android Gradle build must include
    /// androidx.javascriptengine:javascriptengine:1.1.1 from Google Maven.
    /// Preserve the androidx.javascriptengine package when using R8 because Unity calls it through JNI.</remarks>
    public sealed class AndroidJavaScriptSandbox : IDisposable
    {
        private AndroidJavaObject sandbox;

        private AndroidJavaScriptSandbox(AndroidJavaObject sandbox)
        {
            this.sandbox = sandbox;
        }

        /// <summary>Connect once on Unity's main thread before attaching document runtimes.</summary>
        public static async UniTask<AndroidJavaScriptSandbox> ConnectAsync()
        {
            using var api = new AndroidJavaClass("androidx.javascriptengine.JavaScriptSandbox");
            if (!api.CallStatic<bool>("isSupported"))
                throw new PlatformNotSupportedException("Android JavaScriptEngine is unavailable on this device.");

            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var application = activity.Call<AndroidJavaObject>("getApplicationContext");
            using var future = api.CallStatic<AndroidJavaObject>("createConnectedInstanceAsync", application);
            while (!future.Call<bool>("isDone"))
                await UniTask.Yield();

            var connected = new AndroidJavaScriptSandbox(future.Call<AndroidJavaObject>("get"));
            try
            {
                connected.RequireFeature("JS_FEATURE_ISOLATE_MAX_HEAP_SIZE");
                connected.RequireFeature("JS_FEATURE_ISOLATE_TERMINATION");
                connected.RequireFeature("JS_FEATURE_EVALUATE_WITHOUT_TRANSACTION_LIMIT");
                return connected;
            }
            catch
            {
                connected.Dispose();
                throw;
            }
        }

        private void RequireFeature(string feature)
        {
            if (!sandbox.Call<bool>("isFeatureSupported", feature))
                throw new PlatformNotSupportedException($"Android JavaScriptEngine lacks {feature}.");
        }

        public IHomlJavaScriptRuntime CreateRuntime() => new AndroidJavaScriptRuntime(this);

        internal AndroidJavaObject CreateIsolate()
        {
            if (sandbox == null)
                throw new ObjectDisposedException(nameof(AndroidJavaScriptSandbox));

            using var parameters = new AndroidJavaObject("androidx.javascriptengine.IsolateStartupParameters");
            parameters.Call("setMaxHeapSizeBytes", 16L * 1024 * 1024);
            parameters.Call("setMaxEvaluationReturnSizeBytes", AndroidJavaScriptRuntime.MaxReplySize);
            return sandbox.Call<AndroidJavaObject>("createIsolate", parameters);
        }

        public void Dispose()
        {
            var process = sandbox;
            sandbox = null;
            Close(process);
        }

        internal static void Close(AndroidJavaObject resource)
        {
            if (resource == null)
                return;
            using (resource)
                resource.Call("close");
        }
    }
}
#endif
