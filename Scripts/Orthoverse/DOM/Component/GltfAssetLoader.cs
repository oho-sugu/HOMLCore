using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using UniGLTF;
using UnityEngine;
using UnityEngine.Networking;

namespace Orthoverse.DOM.Component
{
    internal static class GltfAssetLoader
    {
        internal static async UniTask<byte[]> Download(Uri uri, CancellationToken token)
        {
            using var request = UnityWebRequest.Get(uri);
            request.timeout = 30;
            await request.SendWebRequest().WithCancellation(token);
            return request.downloadHandler.data;
        }

        internal static async UniTask<GltfData> Parse(
            byte[] bytes, string name, Uri modelUri, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (bytes.Length >= 4 && bytes[0] == 'g' && bytes[1] == 'l' && bytes[2] == 'T' && bytes[3] == 'F')
                return new GlbBinaryParser(bytes, name).Parse();

            var json = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            var storage = new DownloadedResources(modelUri);
            var data = GlbLowLevelParser.ParseGltf(name, json, Array.Empty<GlbChunk>(), storage, new MigrationFlags());
            try
            {
                // UniGLTF unescapes image URIs for filesystem access. Restore the encoded
                // form before resolving HTTP paths so encoded delimiters remain intact.
                var originalImages = JsonUtility.FromJson<ImageReferences>(json)?.images;
                for (int i = 0; i < data.GLTF.images.Count; i++)
                {
                    var image = data.GLTF.images[i];
                    var original = originalImages != null && i < originalImages.Length
                        ? originalImages[i]?.uri
                        : null;
                    if (!string.IsNullOrEmpty(original) && !original.StartsWith("data:", StringComparison.Ordinal))
                        image.uri = original;
                    await storage.Fetch(image.uri, token);
                }

                foreach (var buffer in data.GLTF.buffers)
                    await storage.Fetch(buffer.uri, token);

                token.ThrowIfCancellationRequested();
                return data;
            }
            catch
            {
                data.Dispose();
                throw;
            }
        }

        private sealed class DownloadedResources : IStorage
        {
            private readonly Uri modelUri;
            private readonly Dictionary<Uri, byte[]> resources = new Dictionary<Uri, byte[]>();

            internal DownloadedResources(Uri modelUri) => this.modelUri = modelUri;

            internal async UniTask Fetch(string reference, CancellationToken token)
            {
                if (string.IsNullOrEmpty(reference) || reference.StartsWith("data:", StringComparison.Ordinal))
                    return;

                var uri = GltfModel.ResolveModelUri(modelUri, reference);
                if (!resources.ContainsKey(uri))
                    resources.Add(uri, await Download(uri, token));
            }

            public ArraySegment<byte> Get(string reference)
            {
                var uri = GltfModel.ResolveModelUri(modelUri, reference);
                if (!resources.TryGetValue(uri, out var bytes))
                    throw new InvalidOperationException("The glTF importer requested an undeclared resource.");

                return new ArraySegment<byte>(bytes);
            }
        }

        [Serializable]
        private sealed class ImageReferences
        {
            public ImageReference[] images = null;
        }

        [Serializable]
        private sealed class ImageReference
        {
            public string uri = null;
        }
    }
}
