using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Orthoverse.DOM;
using UnityEngine;

namespace Orthoverse.Samples
{
    /// <summary>Add this component to a scene object and build the scene for Android or iOS.</summary>
    /// <remarks>Android requires androidx.javascriptengine:javascriptengine:1.1.1 from Google Maven
    /// in the Unity library's Gradle dependencies. If R8 is enabled, keep androidx.javascriptengine.**
    /// iOS uses JavaScriptCore for the trusted script embedded in this sample.
    /// Assign an unlit material asset to the DocumentManager's Flat Material Template
    /// so its shader is included in the player build.</remarks>
    [RequireComponent(typeof(DocumentManager))]
    public sealed class MobileJavaScriptHost : MonoBehaviour
    {
        private const float ExpectedPosition = 0.6f;
        private const string Markup = @"<a-scene>
            <a-box id=""indicator"" material=""shader: flat; color: #4CC3D9""></a-box>
            <script>const readingOperation = 'sample.reading';</script>
            <script>
                function start() {
                    homl.callApi(readingOperation, 'desk').then(value =>
                        homl.setPosition('indicator', Number(value), 0, 0));
                }
            </script>
            </a-scene>";

        private Container container;
#if UNITY_ANDROID && !UNITY_EDITOR
        private AndroidJavaScriptSandbox sandbox;
#endif

        private void Awake()
        {
            var manager = GetComponent<DocumentManager>();
            if (string.IsNullOrEmpty(manager.ElementLayerString))
                manager.ElementLayerString = "Default";
            if (string.IsNullOrEmpty(manager.DocumentLayerString))
                manager.DocumentLayerString = "Ignore Raycast";
        }

        private void Start()
        {
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            OpenExample().Forget(Debug.LogException);
#endif
        }

#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
        private async UniTask OpenExample()
        {
            var lifetime = destroyCancellationToken;
            IHomlJavaScriptRuntime pendingRuntime = null;
            try
            {
#if UNITY_ANDROID
                var connected = await AndroidJavaScriptSandbox.ConnectAsync();
                if (lifetime.IsCancellationRequested)
                {
                    connected.Dispose();
                    return;
                }

                sandbox = connected;
                pendingRuntime = sandbox.CreateRuntime();
#else
                pendingRuntime = IosJavaScriptCoreRuntime.CreateForTrustedScripts();
#endif
                var manager = GetComponent<DocumentManager>();
                manager.ResolvePlacement ??= (_, _, _, _) => new Pose(Vector3.forward * 2, Quaternion.identity);
                container = await manager.OpenMarkupAsync(Markup, new Uri("https://example.org/sample.homl"),
                    cancellationToken: lifetime);
                var operations = new Dictionary<string, HomlApiOperation>
                {
                    ["sample.reading"] = (payload, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (payload != "desk")
                            throw new UnauthorizedAccessException();
                        return UniTask.FromResult("0.6");
                    }
                };
                var document = container.GetCurrent();
                document.AttachJavaScriptRuntime(pendingRuntime, id => id == "indicator", operations);
                pendingRuntime = null;
                var indicator = document.GetEntityByID("indicator").transform;
                var deadline = Time.realtimeSinceStartupAsDouble + 10;
                while (indicator.localPosition.x != ExpectedPosition)
                {
                    if (Time.realtimeSinceStartupAsDouble >= deadline)
                        throw new TimeoutException("HOML sample API result did not reach the indicator.");
                    await UniTask.Yield(PlayerLoopTiming.Update, lifetime);
                }
                Debug.Log("HOML sample API result applied to indicator.", this);
            }
            catch
            {
                CloseExample();
                throw;
            }
            finally
            {
                pendingRuntime?.Dispose();
            }
        }
#endif

        private void OnDestroy() => CloseExample();

        private void CloseExample()
        {
            if (container != null)
            {
                container.Dispose();
                container = null;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            sandbox?.Dispose();
            sandbox = null;
#endif
        }
    }
}
