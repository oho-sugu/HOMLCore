using System.Threading;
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
            if (this == null || NavigationCompleted == null)
                return;

            foreach (Action<HomlLinkRequest, LinkOutcome> subscriber in NavigationCompleted.GetInvocationList())
            {
                try { subscriber(request, outcome); }
                catch (Exception) { Debug.LogWarning("A HOML navigation subscriber failed."); }
            }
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

        public void setPostInitDocumentDelegate(postInitDocument _p){
            _postInitDocument += _p;
        }
        private postRenewDocument _postRenewDocument;
        public void setPostRenewDocumentDelegate(postRenewDocument _p){
            _postRenewDocument += _p;
        }
        public postLinkAction _postLinkAction;
        public void setPostLinkAction(postLinkAction _p){
            _postLinkAction += _p;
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
            OpenAsync(source, address, mode, parameter).Forget(Debug.LogException);
        }

        public async UniTask<Container> OpenAsync(
            Document source, string address, OpenMode mode, object parameter = null,
            CancellationToken cancellationToken = default)
        {
            var uri = source == null ? new Uri(address) : new Uri(source.uri, address);
            return await OpenDocument(source, uri, mode, parameter, null, cancellationToken);
        }

        /// <summary>Opens supplied HOML and uses its absolute base URI to resolve links and assets.</summary>
        public UniTask<Container> OpenMarkupAsync(string markup, Uri baseUri, Document source = null,
            OpenMode mode = OpenMode.blank, object parameter = null, CancellationToken cancellationToken = default)
        {
            if (markup == null)
                throw new ArgumentNullException(nameof(markup));
            if (baseUri == null || !baseUri.IsAbsoluteUri)
                throw new ArgumentException("The document base URI must be absolute.", nameof(baseUri));

            return OpenDocument(source, baseUri, mode, parameter, markup, cancellationToken);
        }

        private async UniTask<Container> OpenDocument(
            Document source, Uri uri, OpenMode mode, object parameter, string markup,
            CancellationToken cancellationToken)
        {
            if (mode != OpenMode.blank && mode != OpenMode.self)
                throw new ArgumentOutOfRangeException(nameof(mode));

            var target = mode == OpenMode.self && source != null
                ? source.GetComponentInParent<Container>()
                : null;
            var origin = source != null && source.transform.parent != null
                ? transform.InverseTransformPoint(source.transform.parent.position)
                : Vector3.zero;
            var targetLifetime = target != null ? target.destroyCancellationToken : default;

            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, destroyCancellationToken, targetLifetime);
            var resources = new HomlResourceAccess(uri, ResourceProvider);
            var token = lifetime.Token;
            token.ThrowIfCancellationRequested();

            GameObject errorPrefab = null;
            if (markup == null)
            {
                try
                {
                    markup = await resources.ReadMarkup(token);
                }
                catch (UnityWebRequestException error)
                {
                    errorPrefab = error.ResponseCode == 404 ? Cube404 : CubeError;
                    if (errorPrefab == null)
                        throw;

                    markup = "";
                }
            }

            var document = await p.Parse(uri, markup, StandardMaterialTemplate, FlatMaterialTemplate, resources, token);
            Container created = null;
            try
            {
                token.ThrowIfCancellationRequested();
                if (target != null && target.GetCurrent() != source)
                    throw new OperationCanceledException("The source document is no longer current.");

                document.gameObject.layer = DocumentLayer;
                document.dm = this;
                if (errorPrefab != null)
                {
                    Instantiate(errorPrefab, document.transform, false);
                    document.resetBoxCollider();
                }

                if (target == null)
                {
                    var pose = ResolvePlacement?.Invoke(document, source, origin, parameter) ??
                        new Pose(Placement.PlacementManager.GetNewPosition(origin), Quaternion.identity);
                    token.ThrowIfCancellationRequested();
                    created = new GameObject("Container").AddComponent<Container>();
                    created.HistoryLimit = Math.Max(1, DefaultHistoryLimit);
                    created.transform.SetParent(transform, false);
                    created.transform.SetLocalPositionAndRotation(pose.position, pose.rotation);
                    target = created;
                }

                document.transform.SetParent(target.transform, false);
                target.Add(document);
            }
            catch
            {
                document.Dispose();
                if (created != null)
                    created.Dispose();
                throw;
            }

            if (created != null)
                _postInitDocument?.Invoke(target, parameter);
            else
                _postRenewDocument?.Invoke(target);

            return target;
        }
    }
}
