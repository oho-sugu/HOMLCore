using System.Threading;
using System.Collections.Generic;
using UnityEngine;
using System;

using Orthoverse.DOM;
using Orthoverse.DOM.Component;
using Orthoverse.DOM.Entity;

using Cysharp.Threading.Tasks;


namespace Orthoverse
{
    public class Parser
    {
        private static Parser _instance = new Parser();

        public static Parser getInstance(){
            return _instance;
        }

        private Parser(){
            // Initialize elementsTemplate
            ComponentFactory.init();
            EntityFactory.init();
        }

        private static async UniTask<Texture2D> LoadTexture(Document document, Uri uri, CancellationToken token)
        {
            var address = uri.AbsoluteUri;
            if (document.TexturesByUri.TryGetValue(address, out var existing))
                return existing;

            try
            {
                var texture = await document.Resources.ReadTexture(uri, token);
                document.TexturesByUri.Add(address, texture);
                return texture;
            }
            catch (UnityWebRequestException error)
            {
                Debug.LogException(error);
                return null;
            }
        }

        private async UniTask<byte[]> downloadData(HomlResourceAccess resources, Uri uri, CancellationToken token)
        {
            try
            {
                return await resources.ReadBytes(uri, HomlResourceKind.Asset, token);
            }
            catch (UnityWebRequestException error)
            {
                Debug.LogException(error);
                return null;
            }
        }

        public UniTask<Document> parse(Uri uri, string homl, CancellationToken token = default) =>
            Parse(uri, homl, null, null, new HomlResourceAccess(uri, null), token);

        internal async UniTask<Document> Parse(Uri uri, string homl, UnityEngine.Material standardTemplate,
            UnityEngine.Material flatTemplate, HomlResourceAccess resources, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var markup = HomlMarkup.Parse(homl);
            var root = new GameObject();
            root.SetActive(false);
            var doc = root.AddComponent<Document>();
            doc.uri = uri;
            doc.StandardMaterialTemplate = standardTemplate;
            doc.FlatMaterialTemplate = flatTemplate;
            doc.Resources = resources;

            try
            {
                await PopulateDocument(markup, doc, token);
                return doc;
            }
            catch
            {
                doc.Dispose();
                throw;
            }
        }

        private async UniTask PopulateDocument(
            HomlMarkup markup, Document doc, CancellationToken token)
        {
            var scripts = new string[markup.JavaScript.Count];
            Dictionary<string, string> externalScripts = null;
            for (var i = 0; i < scripts.Length; i++)
            {
                var script = markup.JavaScript[i];
                if (script.Source == null)
                {
                    scripts[i] = script.Text;
                    continue;
                }

                if (script.Source.Length == 0 || !Uri.TryCreate(doc.uri, script.Source, out var uri))
                    throw new FormatException("The external JavaScript source URI is invalid.");

                externalScripts ??= new Dictionary<string, string>(StringComparer.Ordinal);
                var address = uri.AbsoluteUri;
                if (!externalScripts.TryGetValue(address, out var text))
                {
                    text = await doc.Resources.ReadJavaScript(uri, token);
                    externalScripts.Add(address, text);
                }
                scripts[i] = text;
            }
            doc.SetJavaScriptSource(scripts);

            Dictionary<string, byte[]> preloadedAssets = null;
            foreach (var n in markup.Assets){
                string id;
                switch(n.Name){
                    case "img":
                        id = n.GetAttribute("id");
                        if(id != ""){
                            if(!doc.textures.ContainsKey(id)){
                                string src = n.GetAttribute("src");
                                if(src!=""){
                                    var srcuri = ParseUtil.absoluteUri(doc.uri, src);
                                    if(srcuri != null) {
                                        var tex = await LoadTexture(doc, srcuri, token);
                                        if(tex != null) { doc.textures.Add(id, tex); }
                                    }
                                }
                            } else {
                                Debug.Log("Duplicate key for textures");
                            }
                        }
                        break;
                    case "a-asset-item":
                        id = n.GetAttribute("id");
                        if (id.Length == 0)
                            break;
                        if (doc.AssetSourceUris.ContainsKey(id))
                        {
                            Debug.Log("Duplicate key for asset-item");
                            break;
                        }

                        var sourceAttribute = n.GetAttribute("src");
                        if (sourceAttribute.Length == 0)
                            break;
                        var assetUri = ParseUtil.absoluteUri(doc.uri, sourceAttribute);
                        if (assetUri == null)
                            break;

                        if (!string.Equals(n.GetAttribute("preload"), "false", StringComparison.OrdinalIgnoreCase))
                        {
                            preloadedAssets ??= new Dictionary<string, byte[]>(StringComparer.Ordinal);
                            var address = assetUri.AbsoluteUri;
                            if (!preloadedAssets.TryGetValue(address, out var data))
                            {
                                data = await downloadData(doc.Resources, assetUri, token);
                                if (data == null)
                                    break;
                                preloadedAssets.Add(address, data);
                            }
                            doc.assetItems.Add(id, data);
                        }
                        doc.AssetSourceUris.Add(id, assetUri);
                        break;
                    default:
                        break;
                }
            }
            foreach (var imageSource in markup.ImageSources)
            {
                if (Uri.TryCreate(doc.uri, imageSource, out var uri))
                    await LoadTexture(doc, uri, token);
            }

            foreach (var script in markup.LuaScripts){
                doc.addScript(script);
            }

            token.ThrowIfCancellationRequested();
            parseRecurse(markup.Roots, doc, doc.transform);
            doc.Initialize();
        }

        private EntityBase[] parseRecurse(IReadOnlyList<HomlElement> nodes, Document doc, Transform parent){
            List<EntityBase> entities = new List<EntityBase>();
            foreach(var node in nodes){
                System.Type entityType;
                if((entityType = EntityTemplate.getEntity(node.Name)) != null){
                    GameObject g = new GameObject();
                    g.transform.SetParent(parent, false);
                    g.layer = DocumentManager.ElementLayer;
                    EntityBase entity;
                    entity = g.AddComponent(entityType) as EntityBase;
                    entity.initialize();
                    entity.ParseAttributes(node.Attributes);
                    entity.Construct(doc);
                    if (string.Equals(node.GetAttribute("visible").Trim(), "false", StringComparison.OrdinalIgnoreCase))
                        g.SetActive(false);

                    var childs = parseRecurse(node.Children, doc, g.transform);
                    foreach(EntityBase child in childs){
                        entity.addChild(child);
                    }

                    var id = node.GetAttribute("id");
                    if(id != ""){
                        doc.addIDList(id, entity);
                    }
                    entities.Add(entity);
                } else {
                    if(node.Name == "#comment" || node.Name == "#text"){
                        //Debug.Log(node.OuterHtml);
                    } else if(node.Name == "html") {
                        // Do something for html tag
                    } else if(node.Name == "head") {
                        // Do something for head tag
                    } else if(node.Name == "title") {
                        if(node.Title.Length > 0){
                            doc.title = node.Title;
                        }
                    } else if(node.Name == "body") {
                        var boundsAttr = node.GetAttribute("bounds");
                        if(boundsAttr != ""){
                            Dictionary<string,string> attrdic = new Dictionary<string, string>();
                            ParseUtil.parseAttribute(boundsAttr, ref attrdic);
                            string center = attrdic.TryGetValue("center", out center) ? center : "";
                            string size = attrdic.TryGetValue("size", out size) ? size : "";
                            if(center != "" && size != ""){
                                doc.bounds.center = ParseUtil.parseVec3(center);
                                doc.bounds.size = ParseUtil.parseVec3(size);
                                doc.boundsGiven = true;
                            }
                        }
                    } else {
                        //Debug.Log(node.Name + " Not found. Do you register EntityFactory?");
                    }
                    entities.AddRange(parseRecurse(node.Children, doc, parent));
                }
            }
            return entities.ToArray();
        }
    }
}
