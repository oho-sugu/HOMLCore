using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System;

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
        // private script
        private EntityBase[] rootEntity;
        public string title;
        private string originalHoml;
        public Uri uri;
        public string script;
        private Script _scriptContext;
        public OnClick event_click;
        public OnOver event_over;
        public OnOut event_out;

        public Bounds bounds;
        public bool boundsGiven = false;

        private Dictionary<string, EntityBase> EntityByID = new Dictionary<string, EntityBase>();

        public Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();
        public Dictionary<string, byte[]> assetItems = new Dictionary<string, byte[]>();

        public DocumentManager dm;

        [MoonSharpHidden]
        public void init(EntityBase[] roots, string original){
            gameObject.name = "Document";
            rootEntity = roots;
            originalHoml = original;
            foreach(EntityBase node in roots){
                node.gameObject.transform.SetParent(this.gameObject.transform,false);
            }
            documentCollider = gameObject.AddComponent<BoxCollider>();
            documentCollider.isTrigger = true;
            resetBoxCollider();
        }

        private BoxCollider documentCollider;

        [MoonSharpHidden]
        public void resetBoxCollider()
        {
            bool hasBounds = boundsGiven;
            if (!boundsGiven)
            {
                bounds = default;
                CollectBounds(transform, Matrix4x4.identity, ref bounds, ref hasBounds);
            }

            documentCollider.center = bounds.center;
            documentCollider.size = bounds.size;
            documentCollider.enabled = hasBounds;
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
        public void addScript(string str){
            script += str;
        }

        [MoonSharpHidden]
        public void addIDList(string id, EntityBase entity){
            EntityByID.Add(id,entity);
        }

        public EntityBase GetEntityByID(string id){
            EntityBase e;
            e = EntityByID.TryGetValue(id,out e) ? e : null;
            return e;
        }

        // Start is called before the first frame update
        [MoonSharpHidden]
        void Start()
        {
            _scriptContext = new Script();
            UserData.RegistrationPolicy = InteropRegistrationPolicy.Automatic;
            _scriptContext.Globals["document"] = this;
            if(script != null) _scriptContext.DoString(script);
            
            try{
                _scriptContext.Call(_scriptContext.Globals["start"]);
            } catch (Exception e){
            }
        }

        private bool hasUpdate = true;
        // Update is called once per frame
        [MoonSharpHidden]
        void Update()
        {
            if(hasUpdate){
                try{
                    _scriptContext.Call(_scriptContext.Globals["update"]);
                } catch (Exception e){
                    hasUpdate = false;
                }
            }
        }

        [MoonSharpHidden]
        public void RunScript(string _scr){
            _scriptContext.DoString(_scr);

        }

        [MoonSharpHidden]
        public void Dispose(){
            if (this != null)
            {
                gameObject.SetActive(false);
                ReleaseAssets();
                Destroy(gameObject);
            }
        }
        private void OnDestroy() => ReleaseAssets();

        private void ReleaseAssets()
        {
            foreach (var texture in textures.Values)
                Destroy(texture);

            textures.Clear();
            assetItems.Clear();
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
        }
    }
}
