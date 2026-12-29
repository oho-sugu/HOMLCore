using System.Threading;
using System.Collections.Generic;
using UnityEngine;

using System;

using Orthoverse.DOM;
using Orthoverse.DOM.Entity;
using Cysharp.Threading.Tasks;

namespace Orthoverse
{
    public delegate void postInitDocument(Container container, object param);
    public delegate void postRenewDocument(Container container);

    public delegate void postLinkAction(EntityBase entity);

    /// <summary>Returns a pose in the DocumentManager's local space for a newly opened container.</summary>
    public delegate Pose DocumentPlacement(Document document, Document source, Vector3 origin, object parameter);

    public enum OpenMode{
        blank,
        self
    }
    public class DocumentManager : MonoBehaviour
    {
        private static Parser p = Parser.getInstance();
        private readonly HashSet<PreparedDocument> preparations = new HashSet<PreparedDocument>();
        private bool committing;
        private bool destroyed;

        public string ElementLayerString;
        public string DocumentLayerString;

        public GameObject Cube404;
        public GameObject CubeError;

        [Tooltip("Optional material template used for standard HOML surfaces.")]
        public UnityEngine.Material StandardMaterialTemplate;
        [Tooltip("Optional unlit material template used for flat HOML surfaces.")]
        public UnityEngine.Material FlatMaterialTemplate;
        
        public static int ElementLayer;
        public static int DocumentLayer;


        public DocumentPlacement ResolvePlacement { get; set; }
        public HomlResourceProvider ResourceProvider { get; set; }
        public IHomlNavigationHandler NavigationHandler { get; set; }
        public LinkPolicy NavigationPolicy { get; set; } = LinkPolicy.Standalone;
        public event Action<HomlLinkRequest, LinkOutcome> NavigationCompleted;
        public event Action<Document, JavaScriptFaultKind, Exception> JavaScriptFaulted;

        internal void SelectLink(EntityBase entity, string href, string target)
        {
            var source = entity.rootDocument;
            var container = source.GetComponentInParent<Container>();
            if (!IsCurrentLinkSource(entity, source, container) || source.uri?.IsAbsoluteUri != true)
                return;

            var request = new HomlLinkRequest(source, entity.DocumentId, href, target);
            ObserveNavigation(entity, container, request).Forget();
        }

        private bool IsCurrentLinkSource(EntityBase entity, Document source, Container container) =>
            this != null && entity != null && entity.isActiveAndEnabled && entity.rootDocument == source &&
            source != null && !source.IsDisposed && source.isActiveAndEnabled && source.dm == this &&
            entity.transform.IsChildOf(source.transform) &&
            container != null && source.transform.parent == container.transform &&
            container.transform.parent == transform && container.GetCurrent() == source;

        private async UniTask ObserveNavigation(EntityBase entity, Container container, HomlLinkRequest request)
        {
            LinkOutcome outcome;
            try
            {
                var source = request.SourceDocument;
                var standalone = NavigationPolicy == LinkPolicy.Standalone;
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
                    source.SelectionLifetime, destroyCancellationToken);
                var token = lifetime.Token;
                var handler = NavigationHandler;
                outcome = handler != null ? await handler.NavigateAsync(request, token) : LinkOutcome.UseDefault;
                await UniTask.SwitchToMainThread();

                if (outcome == LinkOutcome.UseDefault)
                {
                    if (!standalone || NavigationPolicy != LinkPolicy.Standalone)
                        outcome = LinkOutcome.Denied;
                    else if (token.IsCancellationRequested || !IsCurrentLinkSource(entity, source, container))
                        outcome = LinkOutcome.Cancelled;
                    else
                    {
                        var mode = request.RawTarget == null || request.RawTarget == "_blank"
                            ? OpenMode.blank : OpenMode.self;
                        await OpenAsync(source, request.RawHref, mode, cancellationToken: token);
                        outcome = LinkOutcome.Handled;
                    }
                }
                else if (!Enum.IsDefined(typeof(LinkOutcome), outcome))
                    outcome = LinkOutcome.Failed;
            }
            catch (OperationCanceledException)
            {
                outcome = LinkOutcome.Cancelled;
            }
            catch (Exception)
            {
                outcome = LinkOutcome.Failed;
            }

            await UniTask.SwitchToMainThread();
            if (this != null && !destroyed)
                Notify(NavigationCompleted, subscriber => subscriber(request, outcome));
        }

        /// <summary>Maximum documents that may advance scripts per frame across all managers.</summary>
        /// <remarks>Zero suspends scheduled scripts across all managers until a positive limit is restored.</remarks>
        public static int MaxScriptDocumentsPerFrame
        {
            get => DocumentUpdateScheduler.ScriptBudget;
            set => DocumentUpdateScheduler.ScriptBudget = value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(value));
        }

        /// <summary>Optional elapsed-time budget for starting scheduled script updates each frame.</summary>
        /// <remarks>An update already in progress runs to completion. Bounds work still runs.</remarks>
        public static TimeSpan? ScriptTimeBudgetPerFrame
        {
            get => DocumentUpdateScheduler.ScriptTimeBudget;
            set => DocumentUpdateScheduler.ScriptTimeBudget = value == null || value.Value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(value));
        }
        [Min(1)]
        public int DefaultHistoryLimit = Container.DefaultHistoryLimit;

        private postInitDocument _postInitDocument;
        public event postInitDocument DocumentInitialized
        {
            add => _postInitDocument += value;
            remove => _postInitDocument -= value;
        }

        public void setPostInitDocumentDelegate(postInitDocument _p){
            _postInitDocument += _p;
        }
        private postRenewDocument _postRenewDocument;
        public event postRenewDocument DocumentRenewed
        {
            add => _postRenewDocument += value;
            remove => _postRenewDocument -= value;
        }
        public void setPostRenewDocumentDelegate(postRenewDocument _p){
            _postRenewDocument += _p;
        }
        public postLinkAction _postLinkAction;
        public event postLinkAction LinkReady
        {
            add => _postLinkAction += value;
            remove => _postLinkAction -= value;
        }
        public void setPostLinkAction(postLinkAction _p){
            _postLinkAction += _p;
        }

        internal void NotifyLinkReady(EntityBase entity) => Notify(_postLinkAction, subscriber => subscriber(entity));

        internal void NotifyJavaScriptFault(Document document, JavaScriptFaultKind kind, Exception error) =>
            Notify(JavaScriptFaulted, subscriber => subscriber(document, kind, error));

        private static void Notify<T>(T subscribers, Action<T> invoke) where T : Delegate
        {
            if (subscribers == null)
                return;
            foreach (T subscriber in subscribers.GetInvocationList())
            {
                try { invoke(subscriber); }
                catch (Exception) { Debug.LogWarning("A HOML notification subscriber failed."); }
            }
        }

        void Start(){
            // No Layer is critical. Make 2 layers at preference and Set 2 layer names Element and Document.
            ElementLayer = LayerMask.NameToLayer(ElementLayerString);
            if(ElementLayerString == "" || ElementLayer == -1){
                Debug.Log("Element Layer Not Found. " + ElementLayerString);
                throw new Exception();
            }
            DocumentLayer = LayerMask.NameToLayer(DocumentLayerString);
            if(DocumentLayerString == "" || DocumentLayer == -1){
                Debug.Log("Document Layer Not Found. " + DocumentLayerString);
                throw new Exception();
            }
        }

        public void open(Document source, string address, OpenMode mode, object parameter)
        {
            OpenAsync(source, address, mode, parameter).Forget(error =>
            {
                if (!(error is OperationCanceledException))
                    Debug.LogWarning("A HOML document could not be opened.");
            });
        }

        public async UniTask<Container> OpenAsync(
            Document source, string address, OpenMode mode, object parameter = null,
            CancellationToken cancellationToken = default)
        {
            var uri = ReferenceEquals(source, null) ? new Uri(address) :
                source != null ? new Uri(source.uri, address) : throw new OperationCanceledException();
            using var prepared = await PrepareDocument(source, uri, mode, parameter, null, cancellationToken);
            return prepared.Commit();
        }

        /// <summary>Opens supplied HOML and uses its absolute base URI to resolve links and assets.</summary>
        public UniTask<Container> OpenMarkupAsync(string markup, Uri baseUri, Document source = null,
            OpenMode mode = OpenMode.blank, object parameter = null, CancellationToken cancellationToken = default) =>
            CommitWhenReady(PrepareMarkupAsync(markup, baseUri, source, mode, parameter, cancellationToken));

        private static async UniTask<Container> CommitWhenReady(UniTask<PreparedDocument> operation)
        {
            using var prepared = await operation;
            return prepared.Commit();
        }

        /// <summary>Builds an inactive document that the caller must commit or dispose on the main thread.</summary>
        public UniTask<PreparedDocument> PrepareMarkupAsync(string markup, Uri baseUri, Document source = null,
            OpenMode mode = OpenMode.blank, object parameter = null, CancellationToken cancellationToken = default)
        {
            if (markup == null)
                throw new ArgumentNullException(nameof(markup));
            if (baseUri == null || !baseUri.IsAbsoluteUri)
                throw new ArgumentException("The document base URI must be absolute.", nameof(baseUri));

            return PrepareDocument(source, baseUri, mode, parameter, markup, cancellationToken);
        }

        private async UniTask<PreparedDocument> PrepareDocument(
            Document source, Uri uri, OpenMode mode, object parameter, string markup,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!PlayerLoopHelper.IsMainThread)
                throw new InvalidOperationException("HOML documents must be prepared on the Unity main thread.");
            if (this == null || destroyed)
                throw new OperationCanceledException("The HOML document manager has been destroyed.");
            if (mode != OpenMode.blank && mode != OpenMode.self)
                throw new ArgumentOutOfRangeException(nameof(mode));
            if (committing)
                throw new InvalidOperationException("A HOML document is already being committed.");

            var container = GetSourceContainer(source);
            var target = mode == OpenMode.self ? container : null;
            var generation = target != null ? target.BeginReplacement(source) : 0;
            var origin = source != null && source.transform.parent != null
                ? transform.InverseTransformPoint(source.transform.parent.position)
                : Vector3.zero;

            var preparation = new PreparedDocument(this, source, target, generation, origin, parameter, cancellationToken);
            preparations.Add(preparation);
            var provider = ResourceProvider;
            var resources = new HomlResourceAccess(uri, provider);
            var token = preparation.Token;
            try
            {
                EnsurePreparationValid(preparation);
                GameObject errorPrefab = null;
                if (markup == null)
                {
                    try
                    {
                        markup = await resources.ReadMarkup(token);
                    }
                    catch (UnityWebRequestException error) when (NavigationPolicy == LinkPolicy.Standalone)
                    {
                        token.ThrowIfCancellationRequested();
                        errorPrefab = error.ResponseCode == 404 ? Cube404 : CubeError;
                        if (errorPrefab == null)
                            throw;
                        markup = "";
                    }
                    EnsurePreparationValid(preparation);
                }

                var document = await p.Parse(uri, markup, StandardMaterialTemplate, FlatMaterialTemplate, resources, token);
                preparation.Attach(document);
                EnsurePreparationValid(preparation);

                document.gameObject.layer = DocumentLayer;
                document.dm = this;
                if (errorPrefab != null)
                {
                    Instantiate(errorPrefab, document.transform, false);
                    document.resetBoxCollider();
                }

                EnsurePreparationValid(preparation);
                return preparation;
            }
            catch
            {
                preparation.Dispose();
                throw;
            }
        }

        private Container GetSourceContainer(Document source)
        {
            if (ReferenceEquals(source, null))
                return null;
            if (source == null || source.IsDisposed || source.dm != this || !source.isActiveAndEnabled)
                throw new OperationCanceledException("The source HOML document is no longer available.");

            var container = source.GetComponentInParent<Container>();
            if (container == null || container.IsDisposed || container.GetCurrent() != source ||
                source.transform.parent != container.transform || container.transform.parent != transform)
                throw new OperationCanceledException("The source HOML document is no longer current.");
            return container;
        }

        private void EnsurePreparationValid(PreparedDocument preparation)
        {
            preparation.Token.ThrowIfCancellationRequested();
            if (this == null || destroyed)
                throw new OperationCanceledException("The HOML document manager has been destroyed.");
            var sourceContainer = GetSourceContainer(preparation.Source);
            var target = preparation.Target;
            if (!ReferenceEquals(target, null) && (target == null || target != sourceContainer ||
                !target.CanReplace(preparation.Source, preparation.Generation)))
                throw new OperationCanceledException("The HOML document replacement is stale.");
        }

        internal Container CommitPrepared(PreparedDocument preparation)
        {
            if (!PlayerLoopHelper.IsMainThread)
                throw new InvalidOperationException("HOML document commits must run on the Unity main thread.");
            if (committing)
                throw new InvalidOperationException("A HOML document is already being committed.");

            var document = preparation.Document;
            var target = preparation.Target;
            Container created = null;
            committing = true;
            try
            {
                EnsurePreparationValid(preparation);
                if (document.gameObject.activeSelf || document.transform.parent != null || document.dm != this)
                    throw new InvalidOperationException("A prepared HOML document must stay inactive and unparented until commit.");

                if (ReferenceEquals(target, null))
                {
                    var pose = ResolvePlacement?.Invoke(document, preparation.Source, preparation.Origin,
                        preparation.Parameter) ?? new Pose(Placement.PlacementManager.GetNewPosition(preparation.Origin),
                        Quaternion.identity);
                    EnsurePreparationValid(preparation);
                    created = new GameObject("Container").AddComponent<Container>();
                    created.HistoryLimit = Math.Max(1, DefaultHistoryLimit);
                    created.transform.SetParent(transform, false);
                    created.transform.SetLocalPositionAndRotation(pose.position, pose.rotation);
                    target = created;
                }

                document.transform.SetParent(target.transform, false);
                EnsurePreparationValid(preparation);
                target.Add(document, () => EnsurePreparationValid(preparation), preparation.MarkCommitted);
            }
            catch
            {
                if (created != null && !preparation.IsCommitted)
                {
                    if (document != null && document.transform.parent == created.transform)
                        document.transform.SetParent(null, false);
                    created.Dispose();
                }
                throw;
            }
            finally
            {
                committing = false;
            }

            if (!ReferenceEquals(created, null))
                Notify(_postInitDocument, subscriber => subscriber(target, preparation.Parameter));
            else
                Notify(_postRenewDocument, subscriber => subscriber(target));

            return target;
        }

        internal void Untrack(PreparedDocument preparation) => preparations.Remove(preparation);

        private void OnDestroy()
        {
            destroyed = true;
            NavigationHandler = null;
            NavigationCompleted = null;
            JavaScriptFaulted = null;
            _postInitDocument = null;
            _postRenewDocument = null;
            _postLinkAction = null;
            foreach (var preparation in new List<PreparedDocument>(preparations))
                preparation.Cancel();
        }
    }
}
