using System;
using Cysharp.Threading.Tasks;
using Orthoverse.DOM.Entity;
using UniGLTF;
using UnityEngine;
using UnityEngine.Networking;
using VRMShaders;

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

        private static async UniTask Load(EntityBase entity, string source)
        {
            var token = entity.destroyCancellationToken;
            var document = entity.rootDocument;
            byte[] bytes;
            string modelName;

            source = UnwrapSource(source);
            if (source.StartsWith("#", StringComparison.Ordinal))
            {
                modelName = source.Substring(1);
                if (!document.assetItems.TryGetValue(modelName, out bytes))
                    throw new InvalidOperationException($"glTF asset '{modelName}' was not loaded.");
            }
            else
            {
                var uri = ResolveModelUri(document.uri, source);
                using var request = UnityWebRequest.Get(uri);
                request.timeout = 30;
                await request.SendWebRequest().WithCancellation(token);
                bytes = request.downloadHandler.data;
                modelName = uri.AbsolutePath;
            }

            token.ThrowIfCancellationRequested();
            if (bytes.Length < 4 || bytes[0] != 'g' || bytes[1] != 'l' || bytes[2] != 'T' || bytes[3] != 'F')
                throw new FormatException("This glTF loader requires a binary GLB model.");

            using var data = new GlbBinaryParser(bytes, modelName).Parse();
            using var loader = new ImporterContext(data);
            var instance = await loader.LoadAsync(new RuntimeOnlyAwaitCaller());
            if (token.IsCancellationRequested)
            {
                UnityEngine.Object.Destroy(instance.gameObject);
                return;
            }

            instance.transform.SetParent(entity.transform, false);
            instance.ShowMeshes();
            document.resetBoxCollider();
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
