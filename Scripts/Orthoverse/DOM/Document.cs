using System.Threading;
using Cysharp.Threading.Tasks;
using System.Collections.Generic;
using UnityEngine;
using System;
using Unity.Profiling;

using MoonSharp.Interpreter;
using MoonSharp.Interpreter.Interop;

using Orthoverse.DOM.Entity;

namespace Orthoverse.DOM
{
    public delegate void OnClick();
    public delegate void OnOver();
    public delegate void OnOut();
    [MoonSharpUserData]
    public class Document : MonoBehaviour
    {
        private static readonly ProfilerMarker BoundsMarker = new ProfilerMarker("HOML.Document.CollectBounds");
        // private script
        public string title;
        public Uri uri;
        private string script;
        private LegacyLuaRuntime luaRuntime;
        private IReadOnlyList<string> javaScriptSource = Array.Empty<string>();
        private IHomlJavaScriptRuntime javaScriptRuntime;
        private Func<string, bool> allowPositionChange;
        private Func<string, bool> allowVisibilityChange;
        private Dictionary<string, HomlApiOperation> apiOperations;
        private Func<string, bool> allowApiOperation;
        private TimeSpan? apiTimeout;
        private bool javaScriptStarted;
        private bool boundsNeedRefresh;
        private bool disposed;
        private CancellationTokenSource selectionLifetime;

        internal bool IsDisposed => disposed;
        internal CancellationToken SelectionLifetime =>
            (selectionLifetime ??= new CancellationTokenSource()).Token;
        private bool scriptsPaused;
        private double scriptUpdateInterval;
        private bool proximityPaused;
        private double proximityUpdateInterval;
        private double nextScriptUpdate;
        public OnClick event_click;
        public OnOver event_over;
        public OnOut event_out;

        public Bounds bounds;
        public bool boundsGiven = false;

        private Dictionary<string, EntityBase> EntityByID = new Dictionary<string, EntityBase>();

        public Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();
        /// <summary>Preloaded asset data by ID. Aliases of the same URI share a byte array, which callers should treat as read-only.</summary>
        public Dictionary<string, byte[]> assetItems = new Dictionary<string, byte[]>();
        internal Dictionary<string, Uri> AssetSourceUris { get; } = new Dictionary<string, Uri>();
        private List<UnityEngine.Object> ownedRenderAssets;
        internal HomlResourceAccess Resources { get; set; }
        internal Dictionary<string, Texture2D> TexturesByUri { get; } =
            new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        internal UnityEngine.Material StandardMaterialTemplate { get; set; }
        internal UnityEngine.Material FlatMaterialTemplate { get; set; }

        internal void OwnRenderAsset(UnityEngine.Object asset)
        {
            ownedRenderAssets ??= new List<UnityEngine.Object>();
            ownedRenderAssets.Add(asset);
        }

        public DocumentManager dm;

        [MoonSharpHidden]
        public void init(EntityBase[] roots, string original)
        {
            foreach(EntityBase node in roots){
                node.gameObject.transform.SetParent(this.gameObject.transform,false);
            }
            Initialize();
        }

        internal void Initialize()
        {
            gameObject.name = "Document";
            documentCollider = gameObject.AddComponent<BoxCollider>();
            documentCollider.isTrigger = true;
            resetBoxCollider();
        }

        private BoxCollider documentCollider;

        [MoonSharpHidden]
        public void resetBoxCollider()
        {
            boundsNeedRefresh = false;
            DocumentUpdateScheduler.ClearBoundsPending(this);
            bool hasBounds = boundsGiven;
            if (!boundsGiven)
            {
                using var sample = BoundsMarker.Auto();
                bounds = default;
                CollectBounds(transform, Matrix4x4.identity, ref bounds, ref hasBounds);
            }

            documentCollider.center = bounds.center;
            documentCollider.size = bounds.size;
            documentCollider.enabled = hasBounds;
        }

        /// <summary>Queues a refresh of the document's computed bounds after host-side geometry changes.</summary>
        /// <remarks>Call on the Unity main thread. Repeated requests are coalesced. Explicit HOML bounds take precedence.</remarks>
        [MoonSharpHidden]
        public void InvalidateBounds()
        {
            if (disposed || boundsGiven || documentCollider == null || boundsNeedRefresh)
                return;

            boundsNeedRefresh = true;
            RefreshScheduledWork();
        }

        private static void CollectBounds(
            Transform node, Matrix4x4 toDocument, ref Bounds result, ref bool hasBounds)
        {
            if (node.TryGetComponent<Renderer>(out var renderer))
            {
                var local = renderer.localBounds;
                var min = local.min;
                var max = local.max;
                for (int corner = 0; corner < 8; corner++)
                {
                    var point = toDocument.MultiplyPoint3x4(new Vector3(
                        (corner & 1) == 0 ? min.x : max.x,
                        (corner & 2) == 0 ? min.y : max.y,
                        (corner & 4) == 0 ? min.z : max.z));
                    if (hasBounds)
                        result.Encapsulate(point);
                    else
                    {
                        result = new Bounds(point, Vector3.zero);
                        hasBounds = true;
                    }
                }
            }

            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                var childToDocument = toDocument *
                    Matrix4x4.TRS(child.localPosition, child.localRotation, child.localScale);
                CollectBounds(child, childToDocument, ref result, ref hasBounds);
            }
        }

        [MoonSharpHidden]
        internal void addScript(string str){
            script = script == null ? str : script + "\n" + str;
        }

        [MoonSharpHidden]
        public void addIDList(string id, EntityBase entity){
            EntityByID.Add(id,entity);
            if (entity != null)
                entity.DocumentId ??= id;
        }

        public EntityBase GetEntityByID(string id){
            EntityBase e;
            e = EntityByID.TryGetValue(id,out e) ? e : null;
            return e;
        }

        /// <summary>Enables legacy Lua for a document whose source the host trusts.</summary>
        [MoonSharpHidden]
        public void EnableTrustedLua()
        {
            if (disposed || string.IsNullOrEmpty(script))
                return;
            luaRuntime ??= new LegacyLuaRuntime(this, script);
            RefreshScheduledWork();
        }

        internal void SetJavaScriptSource(IReadOnlyList<string> scripts) => javaScriptSource = scripts;

        public bool HasJavaScript => javaScriptSource.Count > 0;

        /// <summary>Queues a host-selected click on an active entity for onClick(entityId).</summary>
        [MoonSharpHidden]
        public bool TryQueueJavaScriptClick(string entityId) => TryQueueJavaScriptClick(entityId, null);

        internal bool TryQueueJavaScriptClick(string entityId, Func<bool> authorizeDelivery)
        {
            if (!CanRunScripts || string.IsNullOrEmpty(entityId) ||
                !(javaScriptRuntime is IHomlJavaScriptClickRuntime runtime))
                return false;

            var entity = GetEntityByID(entityId);
            bool IsTargetActive() => ReferenceEquals(javaScriptRuntime, runtime) &&
                CanRunScripts && entity != null && entity.isActiveAndEnabled;
            return entity != null && entity.isActiveAndEnabled &&
                runtime.TryQueueClick(entityId, () => IsTargetActive() &&
                    (authorizeDelivery == null || (authorizeDelivery() && IsTargetActive())));
        }

        /// <summary>Transfers ownership of a fresh runtime to this document.</summary>
        /// <remarks>Each scene change requires authorization from its corresponding policy.
        /// API calls require registration and are checked against the optional API policy on dispatch.
        /// With an API policy, the runtime must support rechecking authorization before delivery.
        /// A positive API timeout cancels waiting and signals the operation on the Unity player loop.</remarks>
        [MoonSharpHidden]
        public void AttachJavaScriptRuntime(IHomlJavaScriptRuntime runtime,
            Func<string, bool> authorizePosition = null,
            IReadOnlyDictionary<string, HomlApiOperation> operations = null,
            Func<string, bool> authorizeVisibility = null,
            Func<string, bool> authorizeApiOperation = null,
            TimeSpan? apiTimeout = null)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (disposed || !HasJavaScript || javaScriptRuntime != null)
                throw new InvalidOperationException("A JavaScript runtime cannot be attached to this document.");
            if (apiTimeout.HasValue && apiTimeout.Value <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(apiTimeout));

            if (authorizeVisibility != null && !(runtime is IHomlJavaScriptSceneRuntime))
                throw new NotSupportedException("This JavaScript runtime does not support visibility changes.");

            if (operations != null && operations.Count != 0)
            {
                if (!(runtime is IHomlJavaScriptApiRuntime))
                    throw new NotSupportedException("This JavaScript runtime does not support host API calls.");
                if (authorizeApiOperation != null && !(runtime is IHomlJavaScriptSceneRuntime))
                    throw new NotSupportedException("This JavaScript runtime cannot recheck API authorization before delivery.");
                apiOperations = new Dictionary<string, HomlApiOperation>(operations, StringComparer.Ordinal);
            }
            javaScriptRuntime = runtime;
            allowPositionChange = authorizePosition;
            allowVisibilityChange = authorizeVisibility;
            allowApiOperation = authorizeApiOperation;
            this.apiTimeout = apiTimeout;
            RefreshScheduledWork();
        }

        private void TickJavaScript()
        {
            var runtime = javaScriptRuntime;
            if (runtime == null)
                return;

            var faultKind = JavaScriptFaultKind.Start;
            try
            {
                if (!javaScriptStarted)
                {
                    javaScriptStarted = true;
                    HomlSetPosition setPosition = (id, x, y, z) => TrySetPosition(runtime, id, x, y, z);
                    HomlCallApi callApi = (name, payload, token) => CallApi(runtime, name, payload, token);
                    if (runtime is IHomlJavaScriptSceneRuntime sceneRuntime)
                        sceneRuntime.Start(javaScriptSource, setPosition, callApi,
                            (id, visible) => TrySetVisibility(runtime, id, visible),
                            allowApiOperation == null ? null : name => IsApiResultAuthorized(runtime, name) &&
                                CanRunScripts);
                    else if (runtime is IHomlJavaScriptApiRuntime apiRuntime)
                        apiRuntime.Start(javaScriptSource, setPosition, callApi);
                    else
                        runtime.Start(javaScriptSource, setPosition);
                }

                faultKind = JavaScriptFaultKind.Update;
                if (javaScriptRuntime == runtime && CanRunScripts)
                    runtime.Tick();
            }
            catch (OperationCanceledException)
            {
                if (javaScriptRuntime == runtime)
                    ReleaseJavaScript();
            }
            catch (Exception error)
            {
                if (javaScriptRuntime == runtime)
                    ReleaseJavaScript();
                if (!disposed)
                {
                    Debug.LogWarning($"HOML JavaScript runtime failed during {faultKind}.", this);
                    if (dm != null)
                        dm.NotifyJavaScriptFault(this, faultKind, error);
                }
            }
        }

        private bool TrySetPosition(IHomlJavaScriptRuntime runtime, string id, float x, float y, float z)
        {
            if (javaScriptRuntime != runtime || !CanRunScripts ||
                string.IsNullOrEmpty(id) || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                return false;

            var entity = GetEntityByID(id);
            if (entity == null || !IsSceneChangeAuthorized(allowPositionChange, id) ||
                javaScriptRuntime != runtime || !CanRunScripts || entity == null)
                return false;

            var target = new Vector3(x, y, z);
            var entityTransform = entity.transform;
            if (entityTransform.localPosition.Equals(target))
                return true;

            entityTransform.localPosition = target;
            InvalidateBounds();
            return true;
        }

        private UniTask<string> CallApi(IHomlJavaScriptRuntime runtime, string name,
            string payload, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (javaScriptRuntime != runtime || !CanRunScripts ||
                string.IsNullOrEmpty(name) || apiOperations == null ||
                !apiOperations.TryGetValue(name, out var operation) || operation == null ||
                allowApiOperation?.Invoke(name) == false ||
                javaScriptRuntime != runtime || !CanRunScripts)
                throw new UnauthorizedAccessException("The host has not authorized this operation.");

            token.ThrowIfCancellationRequested();
            var result = apiTimeout.HasValue
                ? InvokeTimedApi(operation, payload, apiTimeout.Value, token)
                : operation(payload, token);
            return allowApiOperation == null ? result : AuthorizeApiResult(runtime, name, result, token);
        }

        private static async UniTask<string> InvokeTimedApi(HomlApiOperation operation, string payload,
            TimeSpan timeout, CancellationToken lifetime)
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            using var timer = cancellation.CancelAfterSlim(timeout, DelayType.Realtime);
            var token = cancellation.Token;
            try
            {
                var result = await operation(payload, token).AttachExternalCancellation(token);
                token.ThrowIfCancellationRequested();
                return result;
            }
            finally
            {
                await UniTask.SwitchToMainThread();
            }
        }

        private async UniTask<string> AuthorizeApiResult(IHomlJavaScriptRuntime runtime, string name,
            UniTask<string> operation, CancellationToken token)
        {
            var result = await operation.AttachExternalCancellation(token);
            await UniTask.SwitchToMainThread();
            token.ThrowIfCancellationRequested();
            if (!IsApiResultAuthorized(runtime, name))
                throw new UnauthorizedAccessException("The host no longer authorizes this operation.");

            return result;
        }

        private bool IsApiResultAuthorized(IHomlJavaScriptRuntime runtime, string name) =>
            javaScriptRuntime == runtime && allowApiOperation?.Invoke(name) != false &&
            javaScriptRuntime == runtime;

        private bool TrySetVisibility(IHomlJavaScriptRuntime runtime, string id, bool visible)
        {
            if (javaScriptRuntime != runtime || !CanRunScripts ||
                string.IsNullOrEmpty(id))
                return false;

            var entity = GetEntityByID(id);
            if (entity == null || !IsSceneChangeAuthorized(allowVisibilityChange, id) ||
                javaScriptRuntime != runtime || !CanRunScripts || entity == null)
                return false;

            entity.gameObject.SetActive(visible);
            return true;
        }

        private bool IsSceneChangeAuthorized(Func<string, bool> policy, string id)
        {
            try
            {
                return policy?.Invoke(id) == true;
            }
            catch (Exception error)
            {
                Debug.LogException(error, this);
                return false;
            }
        }

        private void ReleaseJavaScript()
        {
            var runtime = javaScriptRuntime;
            javaScriptRuntime = null;
            allowPositionChange = null;
            allowVisibilityChange = null;
            apiOperations = null;
            allowApiOperation = null;
            apiTimeout = null;
            javaScriptStarted = false;
            try
            {
                runtime?.Dispose();
            }
            catch (Exception error)
            {
                Debug.LogException(error, this);
            }
        }


        /// <summary>Pauses or throttles scheduled script callbacks. Legacy Lua input callbacks are dispatched separately.</summary>
        [MoonSharpHidden]
        public void SetScriptSchedule(bool paused, double updateIntervalSeconds = 0)
        {
            if (updateIntervalSeconds < 0 || double.IsNaN(updateIntervalSeconds) ||
                double.IsInfinity(updateIntervalSeconds))
                throw new ArgumentOutOfRangeException(nameof(updateIntervalSeconds));

            var previousPause = ScriptsArePaused;
            var previousInterval = EffectiveUpdateInterval;
            scriptsPaused = paused;
            scriptUpdateInterval = updateIntervalSeconds;
            UpdateSchedule(previousPause, previousInterval);
        }

        internal bool IsProximityPaused => proximityPaused;

        internal void SetProximityScriptSchedule(bool paused, double updateIntervalSeconds)
        {
            var previousPause = ScriptsArePaused;
            var previousInterval = EffectiveUpdateInterval;
            proximityPaused = paused;
            proximityUpdateInterval = updateIntervalSeconds;
            UpdateSchedule(previousPause, previousInterval);
        }

        private bool ScriptsArePaused => scriptsPaused || proximityPaused;
        private bool CanRunScripts => !ScriptsArePaused && isActiveAndEnabled &&
            DocumentUpdateScheduler.ScriptBudget != 0;

        /// <summary>Reports suspension due to local policy, proximity, global suspension, or an inactive document.</summary>
        [MoonSharpHidden]
        public bool IsScriptUpdateSuspended => !CanRunScripts;

        /// <summary>The minimum interval in seconds between eligible scheduled script updates.</summary>
        [MoonSharpHidden]
        public double EffectiveUpdateInterval => Math.Max(scriptUpdateInterval, proximityUpdateInterval);

        private void UpdateSchedule(bool previousPause, double previousInterval)
        {
            if (previousPause == ScriptsArePaused && previousInterval == EffectiveUpdateInterval)
                return;

            nextScriptUpdate = 0;
            RefreshScheduledWork();
        }


        private void OnEnable() => RefreshScheduledWork();
        private void OnDisable()
        {
            DocumentUpdateScheduler.Unregister(this);
            EndSelectionLifetime();
        }

        private void EndSelectionLifetime()
        {
            var lifetime = selectionLifetime;
            selectionLifetime = null;
            if (lifetime == null)
                return;

            using (lifetime)
            {
                try { lifetime.Cancel(); }
                catch (AggregateException) { Debug.LogWarning("A HOML link cancellation callback failed."); }
            }
        }

        private bool HasScheduledScript => !ScriptsArePaused && (luaRuntime != null || javaScriptRuntime != null);

        private void RefreshScheduledWork()
        {
            if (!disposed && isActiveAndEnabled && (boundsNeedRefresh || HasScheduledScript))
            {
                DocumentUpdateScheduler.Register(this);
                if (boundsNeedRefresh)
                    DocumentUpdateScheduler.MarkBoundsPending(this);
            }
            else
                DocumentUpdateScheduler.Unregister(this);
        }

        internal void TickScheduledWork(double now)
        {
            RefreshScheduledBounds();
            RunScheduledScripts(now);
        }

        internal void RefreshScheduledBounds()
        {
            if (boundsNeedRefresh)
            {
                resetBoxCollider();
                RefreshScheduledWork();
            }
        }

        internal bool RunScheduledScripts(double now)
        {
            if (!HasScheduledScript || !CanRunScripts || now < nextScriptUpdate)
                return false;

            nextScriptUpdate = now + EffectiveUpdateInterval;
            try
            {
                luaRuntime?.Tick();
            }
            catch (Exception error)
            {
                Debug.LogException(error, this);
                luaRuntime = null;
            }

            if (CanRunScripts)
                TickJavaScript();
            if (!HasScheduledScript && !boundsNeedRefresh)
                DocumentUpdateScheduler.Unregister(this);
            return true;
        }

        [MoonSharpHidden]
        public void Dispose(){
            if (this != null && !disposed)
            {
                disposed = true;
                EndSelectionLifetime();
                DocumentUpdateScheduler.Unregister(this);
                gameObject.SetActive(false);
                luaRuntime = null;
                ReleaseJavaScript();
                ReleaseAssets();
                DestroyOwnedObject(gameObject);
            }
        }
        private void OnDestroy()
        {
            disposed = true;
            EndSelectionLifetime();
            DocumentUpdateScheduler.Unregister(this);
            ReleaseJavaScript();
            ReleaseAssets();
        }

        private void ReleaseAssets()
        {
            if (ownedRenderAssets != null)
            {
                foreach (var asset in ownedRenderAssets)
                    DestroyOwnedObject(asset);
                ownedRenderAssets.Clear();
            }

            if (textures.Count != 0 || TexturesByUri.Count != 0)
            {
                var distinctTextures = new HashSet<Texture2D>(TexturesByUri.Values);
                distinctTextures.UnionWith(textures.Values);
                foreach (var texture in distinctTextures)
                    DestroyOwnedObject(texture);
            }

            textures.Clear();
            TexturesByUri.Clear();
            assetItems.Clear();
            AssetSourceUris.Clear();
        }

        private static void DestroyOwnedObject(UnityEngine.Object asset)
        {
            if (asset == null)
                return;
            if (Application.isPlaying)
                Destroy(asset);
            else
                DestroyImmediate(asset);
        }

        [MoonSharpHidden]
        public void OnClickHandler(){
            event_click?.Invoke();
        }
        [MoonSharpHidden]
        public void OnOverHandler(){
            event_over?.Invoke();
        }
        [MoonSharpHidden]
        public void OnOutHandler(){
            event_out?.Invoke();
        }

        public void SetActive(bool b){
            gameObject.SetActive(b);
            if (!b)
                EndSelectionLifetime();
        }
    }

    internal sealed class LegacyLuaRuntime
    {
        private readonly Document document;
        private readonly string source;
        private Script context;
        private DynValue update;

        public LegacyLuaRuntime(Document document, string source)
        {
            this.document = document;
            this.source = source;
        }

        public void Tick()
        {
            if (context == null)
            {
                context = new Script();
                UserData.RegistrationPolicy = InteropRegistrationPolicy.Automatic;
                context.Globals["document"] = document;
                if (!string.IsNullOrEmpty(source))
                    context.DoString(source);

                var start = context.Globals.Get("start");
                if (start.Type == DataType.Function)
                    context.Call(start);
                update = context.Globals.Get("update");
            }

            if (update.Type == DataType.Function)
                context.Call(update);
        }
    }
}
