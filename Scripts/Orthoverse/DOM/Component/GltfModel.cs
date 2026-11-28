using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Orthoverse.DOM.Entity;
using UniGLTF;
using UnityEngine;

namespace Orthoverse.DOM.Component
{
    public class GltfModel : ComponentBase
    {
        public override void initialize() => name = "gltf-model";

        public override ComponentBase newComponent()
        {
            var component = new GltfModel();
            component.initialize();
            return component;
        }

        public override void Parse(string value)
        {
            value = value.Trim();
            if (value.StartsWith("obj:", StringComparison.Ordinal))
                ParseUtil.parseAttribute(value, ref attrDic);
            else
                attrDic["src"] = value;
        }

        public override void Construct(EntityBase entity)
        {
            if (!attrDic.TryGetValue("src", out var source) && attrDic.TryGetValue("obj", out var legacy))
                source = "#" + legacy.TrimStart('#');

            if (!string.IsNullOrWhiteSpace(source))
                entity.event_start += item => Load(item, source).Forget(Debug.LogException);
        }

        private async UniTask Load(EntityBase entity, string source)
        {
            var token = entity.destroyCancellationToken;
            try
            {
                await LoadModel(entity, source, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Destroying the entity cancels its pending model load.
            }
        }

        private async UniTask LoadModel(EntityBase entity, string source, CancellationToken token)
        {
            var document = entity.rootDocument;
            byte[] bytes;
            string modelName;
            Uri modelUri;

            source = UnwrapSource(source);
            if (source.StartsWith("#", StringComparison.Ordinal))
            {
                modelName = source.Substring(1);
                document.AssetSourceUris.TryGetValue(modelName, out modelUri);
                if (!document.assetItems.TryGetValue(modelName, out bytes))
                {
                    if (modelUri == null)
                        throw new InvalidOperationException($"glTF asset '{modelName}' was not declared.");

                    bytes = await document.Resources.ReadBytes(modelUri, HomlResourceKind.Asset, token);
                }
            }
            else
            {
                modelUri = ResolveModelUri(document.uri, source);
                bytes = await document.Resources.ReadBytes(modelUri, HomlResourceKind.Model, token);
                modelName = modelUri.AbsolutePath;
            }

            using var data = await GltfAssetLoader.Parse(bytes, modelName, modelUri, document.Resources, token);
            token.ThrowIfCancellationRequested();
            var model = await ImportModel(data, token);
            if (token.IsCancellationRequested)
            {
                if (model != null)
                    UnityEngine.Object.Destroy(model);
                return;
            }

            if (model == null)
                throw new InvalidOperationException($"Model '{modelName}' could not be imported.");

            model.transform.SetParent(entity.transform, false);
            document.InvalidateBounds();
        }

        protected virtual async UniTask<GameObject> ImportModel(GltfData data, CancellationToken token)
        {
            using var loader = new ImporterContext(data);
            var instance = await loader.LoadAsync(new RuntimeOnlyAwaitCaller());
            if (!token.IsCancellationRequested)
                instance.ShowMeshes();
            return instance.gameObject;
        }

        internal static string UnwrapSource(string source)
        {
            source = source.Trim();
            if (!source.StartsWith("url(", StringComparison.OrdinalIgnoreCase) || !source.EndsWith(")"))
                return source;

            var address = source.Substring(4, source.Length - 5).Trim();
            if (address.Length >= 2 && (address[0] == '\'' || address[0] == '"') &&
                address[0] == address[address.Length - 1])
                address = address.Substring(1, address.Length - 2);

            return address;
        }

        internal static Uri ResolveModelUri(Uri documentUri, string source)
        {
            if (string.IsNullOrWhiteSpace(source) ||
                !(documentUri != null
                    ? Uri.TryCreate(documentUri, source, out var uri)
                    : Uri.TryCreate(source, UriKind.Absolute, out uri)) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new FormatException("A direct glTF source must resolve to an HTTP(S) URL.");

            return uri;
        }
    }
}
