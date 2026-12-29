using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using Orthoverse.DOM;
using Orthoverse.Interaction;
using UnityEngine;
using UnityEngine.Networking;

namespace Orthoverse.Samples
{
    /// <summary>Add this component to a scene object and build the scene for Android or iOS.</summary>
    /// <remarks>Android requires androidx.javascriptengine:javascriptengine:1.1.1 from Google Maven
    /// in the Unity library's Gradle dependencies. If R8 is enabled, keep androidx.javascriptengine.**
    /// iOS uses JavaScriptCore for the trusted script embedded in this sample.
    /// Assign an unlit material asset to the DocumentManager's Flat Material Template
    /// so its shader is included in the player build.</remarks>
    [RequireComponent(typeof(DocumentManager), typeof(BeamInteraction))]
    public sealed class MobileJavaScriptHost : MonoBehaviour
    {
        private const float ExpectedPosition = 0.6f;
        private const float ClickPosition = 1.2f;
        private const string ProfilingMarkup = @"<a-scene>
            <a-box id=""probe"" material=""shader: flat; color: #4CC3D9"" scale=""0.2 0.2 0.2""></a-box>
            <script>function start() { homl.setPosition('probe', 0, 0.1, 0.1); }</script>
            </a-scene>";
        private const string Markup = @"<a-scene>
            <a-box id=""indicator"" material=""shader: flat; color: #4CC3D9""></a-box>
            <script>const readingOperation = 'sample.reading';</script>
            <script>
                function start() {
                    homl.callApi(readingOperation, 'desk').then(value =>
                        homl.setPosition('indicator', Number(value), 0, 0));
                }
                function onClick(id) {
                    if (id === 'indicator') homl.setPosition(id, 1.2, 0, 0);
                }
            </script>
            </a-scene>";

        private Container container;
        private readonly List<Container> profilingContainers = new List<Container>();
        [Tooltip("Create this many documents in each distance band for profiling. Zero runs the smoke test.")]
        [SerializeField, Min(0)] private int profilingDocumentsPerBand;
        [SerializeField] private Transform profilingViewpoint;
        [Tooltip("Optional host-owned HTTPS endpoint returning the plain-text value 0.6 for the smoke test.")]
        [SerializeField] private string readingEndpoint;
        [Tooltip("Wait for a ray supplied by the host input system instead of simulating selection.")]
        [SerializeField] private bool useHostPointer;
        private bool hostPointerReady;
#if UNITY_IOS && HOML_EXPERIMENTAL_IOS_WORKER
        [SerializeField] private TextAsset workerLauncher;
#endif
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

        /// <summary>Forwards a selection ray from the host's XR or touch input handler.</summary>
        public void SelectFromHostRay(Ray ray)
        {
            if (!hostPointerReady || !isActiveAndEnabled)
                return;

            var beam = GetComponent<BeamInteraction>();
            const int samplePointerId = 0;
            try
            {
                beam.UpdatePointer(samplePointerId, ray, select: true);
            }
            finally
            {
                beam.RemovePointer(samplePointerId);
            }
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
#endif
                var manager = GetComponent<DocumentManager>();
                if (profilingDocumentsPerBand > 0)
                {
                    await OpenProfilingDocuments(manager, CreateRuntime, lifetime);
                    return;
                }
                pendingRuntime = CreateRuntime();
                manager.ResolvePlacement ??= (_, _, _, _) => new Pose(Vector3.forward * 2, Quaternion.identity);
                container = await manager.OpenMarkupAsync(Markup, new Uri("https://example.org/sample.homl"),
                    cancellationToken: lifetime);
                var operations = new Dictionary<string, HomlApiOperation> { ["sample.reading"] = ReadDesk };
                var document = container.GetCurrent();
                document.AttachJavaScriptRuntime(pendingRuntime, id => id == "indicator", operations);
                pendingRuntime = null;
                var indicator = document.GetEntityByID("indicator").transform;
                await WaitForPosition(indicator, ExpectedPosition, "API result", lifetime);
                Debug.Log("HOML sample API result applied to indicator.", this);
                var beam = GetComponent<BeamInteraction>();
                beam.AuthorizeJavaScriptClick = entity => entity.transform == indicator;
                if (useHostPointer)
                {
                    hostPointerReady = true;
                    Debug.Log("HOML sample ready for host pointer selection.", this);
                }
                else
                {
                    beam.SetPointerTarget(0, document.GetEntityByID("indicator"), select: true);
                    beam.RemovePointer(0);
                }
                await WaitForPosition(indicator, ClickPosition, "click", lifetime, useHostPointer);
                Debug.Log("HOML sample click applied to indicator.", this);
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

        private IHomlJavaScriptRuntime CreateRuntime()
        {
#if UNITY_ANDROID
            return sandbox.CreateRuntime();
#elif HOML_EXPERIMENTAL_IOS_WORKER
            if (workerLauncher == null)
                throw new InvalidOperationException("Assign the generated HOML Worker launcher to the sample.");
            return new HomlJavaScriptWorkerRuntime(new IosWorkerTransport(workerLauncher.text));
#else
            return IosJavaScriptCoreRuntime.CreateForTrustedScripts();
#endif
        }
#endif

        private async UniTask OpenProfilingDocuments(DocumentManager manager,
            Func<IHomlJavaScriptRuntime> createRuntime, CancellationToken lifetime)
        {
            if (profilingViewpoint == null || !TryGetComponent<DocumentProximityController>(out var proximity))
                throw new InvalidOperationException("Assign a viewpoint and add DocumentProximityController for profiling.");

            proximity.Configure(profilingViewpoint, wakeDistance: 10);
            var origin = profilingViewpoint.position;
            // Warm every worker before separating the distance bands, so the capture includes suspended workers' memory.
            for (int band = 0; band < 3; band++)
            {
                for (int i = 0; i < profilingDocumentsPerBand; i++)
                {
                    var loaded = await manager.OpenMarkupAsync(ProfilingMarkup,
                        new Uri("https://example.org/profile.homl"), cancellationToken: lifetime);
                    if (lifetime.IsCancellationRequested)
                    {
                        loaded.Dispose();
                        lifetime.ThrowIfCancellationRequested();
                    }
                    profilingContainers.Add(loaded);
                    loaded.transform.position = origin + Vector3.forward * 2;
                    IHomlJavaScriptRuntime runtime = createRuntime();
                    try
                    {
                        loaded.GetCurrent().AttachJavaScriptRuntime(runtime, id => id == "probe");
                        runtime = null;
                    }
                    finally
                    {
                        runtime?.Dispose();
                    }
                }
            }

            var deadline = Time.realtimeSinceStartupAsDouble + 30;
            foreach (var loaded in profilingContainers)
            {
                var probe = loaded.GetCurrent().GetEntityByID("probe").transform;
                while (probe.localPosition.y != 0.1f)
                {
                    if (Time.realtimeSinceStartupAsDouble >= deadline)
                        throw new TimeoutException("A HOML profiling worker did not start.");
                    await UniTask.Yield(PlayerLoopTiming.Update, lifetime);
                }
            }

            lifetime.ThrowIfCancellationRequested();
            for (int i = 0; i < profilingContainers.Count; i++)
            {
                var distance = (i / profilingDocumentsPerBand) switch { 0 => 2, 1 => 6, _ => 15 };
                profilingContainers[i].transform.position = origin + Vector3.forward * distance;
            }
            proximity.RefreshNow();
            Debug.Log("HOML profiling distance bands applied.", this);
        }

        private async UniTask<string> ReadDesk(string payload, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (payload != "desk")
                throw new UnauthorizedAccessException();
            if (string.IsNullOrWhiteSpace(readingEndpoint))
                return "0.6";
            if (!Uri.TryCreate(readingEndpoint, UriKind.Absolute, out var endpoint) ||
                endpoint.Scheme != Uri.UriSchemeHttps || endpoint.UserInfo.Length != 0)
                throw new InvalidOperationException("The reading endpoint must be an HTTPS URL without user information.");

            var body = new ReadingBody();
            using var request = new UnityWebRequest(endpoint, UnityWebRequest.kHttpVerbGET, body, null);
            request.redirectLimit = 0;
            request.timeout = 5;
            await request.SendWebRequest().WithCancellation(token);
            return body.ReadNumber();
        }

        private sealed class ReadingBody : DownloadHandlerScript
        {
            private readonly byte[] body = new byte[64];
            private int length;

            protected override bool ReceiveData(byte[] data, int dataLength)
            {
                if (data == null || dataLength > body.Length - length)
                    return false;
                Buffer.BlockCopy(data, 0, body, length, dataLength);
                length += dataLength;
                return true;
            }

            internal string ReadNumber()
            {
                var text = Encoding.UTF8.GetString(body, 0, length);
                if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                    !float.IsFinite(value))
                    throw new FormatException("The reading endpoint must return a finite number.");
                return value.ToString("R", CultureInfo.InvariantCulture);
            }
        }

        private static async UniTask WaitForPosition(Transform indicator, float position, string action,
            CancellationToken lifetime, bool waitForUser = false)
        {
            var deadline = Time.realtimeSinceStartupAsDouble + 10;
            while (indicator.localPosition.x != position)
            {
                if (!waitForUser && Time.realtimeSinceStartupAsDouble >= deadline)
                    throw new TimeoutException($"HOML sample {action} did not reach the indicator.");
                await UniTask.Yield(PlayerLoopTiming.Update, lifetime);
            }
        }

        private void OnDestroy() => CloseExample();

        private void CloseExample()
        {
            hostPointerReady = false;
            foreach (var loaded in profilingContainers)
                loaded.Dispose();
            profilingContainers.Clear();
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
