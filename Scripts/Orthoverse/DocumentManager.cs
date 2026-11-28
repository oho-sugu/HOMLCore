using System.Threading;
using UnityEngine;
using UnityEngine.Networking;

using System;

using Orthoverse.DOM;
using Orthoverse.DOM.Entity;
using Cysharp.Threading.Tasks;

namespace Orthoverse
{
    public delegate void postInitDocument(Container container, object param);
    public delegate void postRenewDocument(Container container);

    public delegate void postLinkAction(EntityBase entity);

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
        
        public static int ElementLayer;
        public static int DocumentLayer;


//        private static Container currentContainer;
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
            if (mode != OpenMode.blank && mode != OpenMode.self)
                throw new ArgumentOutOfRangeException(nameof(mode));

            var uri = source == null ? new Uri(address) : new Uri(source.uri, address);
            var target = mode == OpenMode.self && source != null
                ? source.GetComponentInParent<Container>()
                : null;
            var origin = source != null && source.transform.parent != null
                ? source.transform.parent.localPosition
                : Vector3.zero;
            var targetLifetime = target != null ? target.destroyCancellationToken : default;

            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, destroyCancellationToken, targetLifetime);
            var token = lifetime.Token;
            token.ThrowIfCancellationRequested();

            string markup;
            GameObject errorPrefab = null;
            try
            {
                using var request = UnityWebRequest.Get(uri);
                await request.SendWebRequest().WithCancellation(token);
                markup = request.downloadHandler.text;
            }
            catch (UnityWebRequestException error)
            {
                errorPrefab = error.ResponseCode == 404 ? Cube404 : CubeError;
                if (errorPrefab == null)
                    throw;

                Debug.LogException(error);
                markup = "";
            }

            var document = await p.parse(uri, markup, token);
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
                    created = new GameObject("Container").AddComponent<Container>();
                    created.transform.SetParent(transform, false);
                    created.transform.localPosition = Placement.PlacementManager.GetNewPosition(origin);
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
