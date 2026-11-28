using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using Orthoverse.DOM.Entity;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Orthoverse.Tests
{
    public sealed class ResourceProviderTests
    {
        [Test]
        public void VrmTagResolvesSourceThroughTheHostProvider()
        {
            var host = new GameObject("VRM resource provider test");
            try
            {
                var manager = host.AddComponent<DocumentManager>();
                var address = new Uri("https://example.org/exhibit/scene.homl");
                var requests = new List<(HomlResourceKind, Uri)>();
                manager.ResourceProvider = (_, uri, kind, _) =>
                {
                    requests.Add((kind, uri));
                    throw new UnauthorizedAccessException("VRM model rejected");
                };
                var document = manager.OpenMarkupAsync(
                    @"<a-vrm-model id=""avatar"" src=""models/avatar.vrm""></a-vrm-model>", address)
                    .GetAwaiter().GetResult().GetCurrent();
                var entity = document.GetEntityByID("avatar");
                Assert.That(entity, Is.TypeOf<AVrmModel>());
                Assert.That(requests, Is.Empty);
                LogAssert.Expect(LogType.Exception, new Regex("UnauthorizedAccessException: VRM model rejected"));
                entity.event_start.Invoke(entity);
                Assert.That(requests, Is.EqualTo(new[] { (HomlResourceKind.Model, new Uri(address, "models/avatar.vrm")) }));
                Assert.That(entity.transform.childCount, Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [UnityTest]
        public IEnumerator HiddenModelStartsFetchingOnFirstActivation()
        {
            yield return new EnterPlayMode();
            yield return VerifyHiddenModelActivation(cancel: true);
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator HiddenModelImportsMeshOnFirstActivation()
        {
            yield return new EnterPlayMode();
            yield return VerifyHiddenModelActivation(cancel: false);
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator HiddenGlbImportsMeshOnFirstActivation()
        {
            yield return new EnterPlayMode();
            yield return VerifyHiddenModelActivation(cancel: false, binary: true);
            yield return new ExitPlayMode();
        }

        private static IEnumerator VerifyHiddenModelActivation(bool cancel, bool binary = false)
        {
            var host = new GameObject("Deferred model test");
            var pending = new UniTaskCompletionSource<byte[]>();
            try
            {
                var manager = host.AddComponent<DocumentManager>();
                manager.ElementLayerString = "Default";
                manager.DocumentLayerString = "Ignore Raycast";
                var requests = new List<Uri>();
                CancellationToken resourceToken = default;
                manager.ResourceProvider = (_, address, kind, token) =>
                {
                    Assert.That(kind, Is.EqualTo(HomlResourceKind.Asset));
                    requests.Add(address);
                    resourceToken = token;
                    return pending.Task;
                };
                var filename = binary ? "model.glb" : "model.gltf";
                var markup = $@"<a-assets>
                    <a-asset-item id=""item"" src=""{filename}"" preload=""false""></a-asset-item>
                    </a-assets><a-gltf-model id=""model"" src=""#item"" visible=""false""></a-gltf-model>";
                var address = new Uri("https://example.org/scene.homl");
                var document = manager.OpenMarkupAsync(markup, address).GetAwaiter().GetResult().GetCurrent();
                yield return null;
                Assert.That(requests, Is.Empty);

                document.GetEntityByID("model").gameObject.SetActive(true);
                yield return null;
                Assert.That(requests, Is.EqualTo(new[] { new Uri(address, filename) }));
                Assert.That(resourceToken.CanBeCanceled, Is.True);

                Mesh importedMesh = null;
                if (!cancel)
                {
                    const string triangle = @"{
                        ""asset"": {""version"": ""2.0""},
                        ""scene"": 0, ""scenes"": [{""nodes"": [0]}],
                        ""nodes"": [{""mesh"": 0}],
                        ""meshes"": [{""primitives"": [{""attributes"": {""POSITION"": 0}}]}],
                        ""accessors"": [{""bufferView"": 0, ""componentType"": 5126, ""count"": 3,
                            ""type"": ""VEC3"", ""min"": [0, 0, 0], ""max"": [1, 1, 0]}],
                        ""bufferViews"": [{""buffer"": 0, ""byteLength"": 36}],
                        ""buffers"": [{""byteLength"": 36}]
                    }";
                    const string vertices = "AAAAAAAAAAAAAAAAAACAPwAAAAAAAAAAAAAAAAAAgD8AAAAA";
                    var bytes = binary
                        ? BuildGlb(triangle, Convert.FromBase64String(vertices))
                        : Encoding.UTF8.GetBytes(triangle.Replace(@"""buffers"": [{""byteLength"": 36}]",
                            $@"""buffers"": [{{""byteLength"": 36, ""uri"": ""data:application/octet-stream;base64,{vertices}""}}]"));
                    pending.TrySetResult(bytes);
                    var entity = document.GetEntityByID("model");
                    var deadline = Time.realtimeSinceStartupAsDouble + 5;
                    while (entity.transform.childCount == 0 && Time.realtimeSinceStartupAsDouble < deadline)
                        yield return null;

                    var mesh = entity.GetComponentInChildren<MeshFilter>();
                    Assert.That(mesh, Is.Not.Null);
                    importedMesh = mesh.sharedMesh;
                    Assert.That(importedMesh.vertexCount, Is.EqualTo(3));
                    Assert.That(entity.GetComponentInChildren<MeshRenderer>().enabled, Is.True);

                    entity.gameObject.SetActive(false);
                    yield return null;
                    entity.gameObject.SetActive(true);
                    yield return null;
                    Assert.That(entity.GetComponentInChildren<MeshFilter>().sharedMesh, Is.SameAs(importedMesh));
                    Assert.That(requests.Count, Is.EqualTo(1));
                }

                document.Dispose();
                yield return null;
                Assert.That(resourceToken.IsCancellationRequested, Is.True);
                if (!cancel)
                {
                    yield return null;
                    Assert.That(importedMesh == null, Is.True, "The imported mesh must be released with its document.");
                }
            }
            finally
            {
                pending.TrySetResult(Array.Empty<byte>());
                Object.Destroy(host);
            }
        }

        private static byte[] BuildGlb(string json, byte[] vertices)
        {
            var jsonBytes = Encoding.UTF8.GetBytes(json);
            int paddedLength = (jsonBytes.Length + 3) & ~3;
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            writer.Write(0x46546C67u); // glTF magic
            writer.Write(2u);
            writer.Write(12 + 8 + paddedLength + 8 + vertices.Length);
            writer.Write(paddedLength);
            writer.Write(0x4E4F534Au); // JSON chunk
            writer.Write(jsonBytes);
            for (int i = jsonBytes.Length; i < paddedLength; i++)
                writer.Write((byte)' ');
            writer.Write(vertices.Length);
            writer.Write(0x004E4942u); // BIN chunk
            writer.Write(vertices);
            return output.ToArray();
        }

        [Test]
        public void CancelingAnOpenDoesNotWaitForTheResourceProvider()
        {
            var host = new GameObject("Resource provider test");
            using var cancellation = new CancellationTokenSource();
            var pending = new UniTaskCompletionSource<byte[]>();
            try
            {
                var manager = host.AddComponent<DocumentManager>();
                manager.ResourceProvider = (_, _, _, _) => pending.Task;
                var open = manager.OpenMarkupAsync(
                    @"<a-assets><a-asset-item id=""model"" src=""model.glb""></a-asset-item></a-assets>",
                    new Uri("https://example.org/scene.homl"), cancellationToken: cancellation.Token);
                Assert.That(open.Status, Is.EqualTo(UniTaskStatus.Pending));
                cancellation.Cancel();
                Assert.That(open.Status.IsCompleted(), Is.True);
                Assert.Catch<OperationCanceledException>(() => open.GetAwaiter().GetResult());
                pending.TrySetResult(new byte[] { 1 });
                Assert.That(host.transform.childCount, Is.Zero);
            }
            finally
            {
                pending.TrySetResult(Array.Empty<byte>());
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void ExternalClassicScriptsUseHostProviderAndKeepDocumentOrder()
        {
            var host = new GameObject("Script resource provider test");
            try
            {
                var manager = host.AddComponent<DocumentManager>();
                var uri = new Uri("https://example.org/exhibit/index.homl");
                var scriptUri = new Uri(uri, "widgets.js?v=1&debug=0");
                var requests = new List<string>();
                manager.ResourceProvider = (documentUri, resourceUri, kind, token) =>
                {
                    Assert.That(documentUri, Is.EqualTo(uri));
                    Assert.That(kind, Is.EqualTo(HomlResourceKind.JavaScript));
                    requests.Add(resourceUri.AbsoluteUri);
                    return UniTask.FromResult(Encoding.UTF8.GetBytes(resourceUri.Fragment == "#variant"
                        ? "runVariant();"
                        : "\uFEFFrunWidget();"));
                };
                const string markup = @"<script>prepare();</script>
                    <script src=""widgets.js?v=1&amp;debug=0"">ignored();</script>
                    <script type=""module"" src=""ignored.js""></script><script>between();</script>
                    <script src=""./widgets.js?v=1&amp;debug=0""></script>
                    <script src=""widgets.js?v=1&amp;debug=0#variant""></script><script>finish();</script>";
                var document = manager.OpenMarkupAsync(markup, uri).GetAwaiter().GetResult().GetCurrent();
                var field = typeof(Orthoverse.DOM.Document).GetField("javaScriptSource",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.That(field.GetValue(document), Is.EqualTo(new[]
                {
                    "prepare();", "runWidget();", "between();", "runWidget();", "runVariant();", "finish();"
                }));
                Assert.That(requests, Is.EqualTo(new[] { scriptUri.AbsoluteUri, scriptUri.AbsoluteUri + "#variant" }));
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void ExternalScriptWithoutHostProviderDoesNotOpenDocument()
        {
            var host = new GameObject("Script resource denial test");
            try
            {
                var manager = host.AddComponent<DocumentManager>();
                var operation = manager.OpenMarkupAsync(@"<script src=""https://example.org/widget.js""></script>",
                    new Uri("https://example.org/world.homl"));
                Assert.Throws<UnauthorizedAccessException>(() => operation.GetAwaiter().GetResult());
                Assert.That(host.transform.childCount, Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void HostServesMarkupTextureAndAssetWithoutNetwork()
        {
            var host = new GameObject("Resource provider test");
            var image = new Texture2D(1, 1);
            try
            {
                image.SetPixel(0, 0, Color.white);
                image.Apply();
                var png = image.EncodeToPNG();
                var uri = new Uri("https://example.org/demo/scene.homl");
                var calls = new List<(HomlResourceKind, Uri)>();
                var manager = host.AddComponent<DocumentManager>();
                manager.ResourceProvider = (document, resource, kind, token) =>
                {
                    Assert.That(document, Is.EqualTo(uri));
                    Assert.That(token.CanBeCanceled, Is.True);
                    calls.Add((kind, resource));
                    switch (kind)
                    {
                        case HomlResourceKind.Markup:
                            return UniTask.FromResult(Encoding.UTF8.GetBytes(@"<a-assets>
                                <img id=""paint"" src=""image.png"">
                                <a-asset-item id=""model"" src=""object.glb""></a-asset-item>
                                <a-asset-item id=""alias"" src=""./object.glb""></a-asset-item>
                                <a-asset-item id=""variant"" src=""object.glb#variant""></a-asset-item>
                                </a-assets><a-scene id=""scene""></a-scene>"));
                        case HomlResourceKind.Texture:
                            return UniTask.FromResult(png);
                        case HomlResourceKind.Asset:
                            return UniTask.FromResult(resource.Fragment == "#variant"
                                ? new byte[] { 6, 8 }
                                : new byte[] { 2, 4 });
                        default:
                            throw new UnauthorizedAccessException();
                    }
                };

                var document = manager.OpenAsync(null, uri.AbsoluteUri, OpenMode.blank)
                    .GetAwaiter().GetResult().GetCurrent();
                Assert.That(calls, Is.EqualTo(new[]
                {
                    (HomlResourceKind.Markup, uri),
                    (HomlResourceKind.Texture, new Uri(uri, "image.png")),
                    (HomlResourceKind.Asset, new Uri(uri, "object.glb")),
                    (HomlResourceKind.Asset, new Uri(uri, "object.glb#variant"))
                }));
                Assert.That(document.GetEntityByID("scene"), Is.Not.Null);
                Assert.That(document.textures["paint"].width, Is.EqualTo(1));
                Assert.That(document.textures["paint"].isReadable, Is.False);
                Assert.That(document.assetItems["model"], Is.EqualTo(new byte[] { 2, 4 }));
                Assert.That(document.assetItems["alias"], Is.SameAs(document.assetItems["model"]));
                Assert.That(document.assetItems["variant"], Is.EqualTo(new byte[] { 6, 8 }));
            }
            finally
            {
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(image);
            }
        }

        [Test]
        public void RejectingAnAssetAbortsTheOpen()
        {
            var host = new GameObject("Resource provider denial test");
            try
            {
                var manager = host.AddComponent<DocumentManager>();
                manager.ResourceProvider = (_, _, _, _) => throw new UnauthorizedAccessException("Rejected");
                const string markup = @"<a-assets>
                    <img id=""image"" src=""https://example.org/network.png"">
                    </a-assets>";
                var operation = manager.OpenMarkupAsync(markup, new Uri("https://example.org/world.homl"));
                Assert.Throws<UnauthorizedAccessException>(() => operation.GetAwaiter().GetResult());
                Assert.That(host.transform.childCount, Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ModelAndItsExternalBufferUseTheSameProvider(bool deferred)
        {
            var host = new GameObject("Model resource provider test");
            try
            {
                var uri = new Uri("https://example.org/scene/main.homl");
                var requests = new List<(HomlResourceKind, Uri)>();
                var manager = host.AddComponent<DocumentManager>();
                manager.ResourceProvider = (document, resource, kind, token) =>
                {
                    Assert.That(document, Is.EqualTo(uri));
                    requests.Add((kind, resource));
                    if (kind == HomlResourceKind.Model || kind == HomlResourceKind.Asset)
                    {
                        const string gltf = @"{ ""asset"": { ""version"": ""2.0"" },
                            ""buffers"": [
                                { ""uri"": ""mesh.bin"", ""byteLength"": 12 },
                                { ""uri"": ""./mesh.bin"", ""byteLength"": 12 },
                                { ""uri"": ""mesh.bin#variant"", ""byteLength"": 12 }
                            ] }";
                        return UniTask.FromResult(Encoding.UTF8.GetBytes(gltf));
                    }

                    if (resource.Fragment == "#variant")
                        throw new UnauthorizedAccessException("Model dependency rejected");
                    return UniTask.FromResult(new byte[12]);
                };

                var markup = deferred
                    ? @"<a-assets><a-asset-item id=""item"" src=""assets/model.gltf"" preload=""false""></a-asset-item></a-assets>
                        <a-gltf-model id=""model"" src=""#item""></a-gltf-model>"
                    : @"<a-gltf-model id=""model"" src=""assets/model.gltf""></a-gltf-model>";
                var document = manager.OpenMarkupAsync(markup, uri)
                    .GetAwaiter().GetResult().GetCurrent();
                Assert.That(requests, Is.Empty);
                var entity = document.GetEntityByID("model");
                LogAssert.Expect(LogType.Exception, new Regex("UnauthorizedAccessException: Model dependency rejected"));
                entity.event_start.Invoke(entity);
                Assert.That(requests.ConvertAll(request => (request.Item1, request.Item2.AbsoluteUri)), Is.EqualTo(new[]
                {
                    (deferred ? HomlResourceKind.Asset : HomlResourceKind.Model, new Uri(uri, "assets/model.gltf").AbsoluteUri),
                    (HomlResourceKind.ModelDependency, new Uri(uri, "assets/mesh.bin").AbsoluteUri),
                    (HomlResourceKind.ModelDependency, new Uri(uri, "assets/mesh.bin#variant").AbsoluteUri)
                }));
                Assert.That(entity.transform.childCount, Is.Zero);
                Assert.That(document.assetItems, Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void ImagePrimitivesShareTexturesAcrossAssetAliasesAndInlineUrls()
        {
            var host = new GameObject("Image primitive test");
            var source = new Texture2D(1, 1);
            try
            {
                source.SetPixel(0, 0, Color.white);
                source.Apply();
                var imageBytes = source.EncodeToPNG();
                var uri = new Uri("https://example.org/exhibit/main.homl");
                var requests = new List<Uri>();
                var manager = host.AddComponent<DocumentManager>();
                manager.ResourceProvider = (_, address, kind, _) =>
                {
                    Assert.That(kind, Is.EqualTo(HomlResourceKind.Texture));
                    requests.Add(address);
                    return UniTask.FromResult(imageBytes);
                };
                const string markup = @"<a-assets><img id=""logo"" src=""images/panel.png"">
                        <img id=""logo-alias"" src=""./images/panel.png""></a-assets>
                    <a-image id=""logo-panel"" src=""#logo""></a-image>
                    <a-image id=""panel"" width=""3"" height=""2"" src=""images/panel.png""></a-image>
                    <a-image id=""variant"" src=""images/panel.png#variant""></a-image>
                    <a-curvedimage id=""copy"" radius=""3"" height=""2"" theta-start=""90"" theta-length=""90""
                        segments-radial=""4"" segments-height=""2"" src=""./images/panel.png""></a-curvedimage>";
                var document = manager.OpenMarkupAsync(markup, uri).GetAwaiter().GetResult().GetCurrent();

                var panel = document.GetEntityByID("panel");
                var copy = document.GetEntityByID("copy");
                var logo = document.GetEntityByID("logo-panel");
                var panelMaterial = panel.GetComponent<MeshRenderer>().sharedMaterial;
                Assert.That(panel, Is.TypeOf<AImage>());
                Assert.That(panel.GetComponent<MeshFilter>().sharedMesh.bounds.size, Is.EqualTo(new Vector3(3, 2, 0)));
                Assert.That(panelMaterial.shader.name, Does.Contain("Unlit"));
                Assert.That(panelMaterial.mainTexture, Is.Not.Null);
                Assert.That(copy, Is.TypeOf<ACurvedImage>());
                var curvedMesh = copy.GetComponent<MeshFilter>().sharedMesh;
                Assert.That(curvedMesh.vertexCount, Is.EqualTo(30));
                Assert.That(curvedMesh.triangles.Length, Is.EqualTo(96));
                Assert.That(curvedMesh.vertices[0].x, Is.EqualTo(3).Within(0.001f));
                Assert.That(curvedMesh.bounds.size.y, Is.EqualTo(2).Within(0.001f));
                Assert.That(curvedMesh.normals[15], Is.EqualTo(-curvedMesh.normals[0]));
                Assert.That(curvedMesh.uv[15], Is.EqualTo(curvedMesh.uv[0]));
                Assert.That(copy.GetComponent<MeshRenderer>().sharedMaterial.mainTexture, Is.SameAs(panelMaterial.mainTexture));
                Assert.That(logo.GetComponent<MeshRenderer>().sharedMaterial.mainTexture, Is.SameAs(document.textures["logo"]));
                Assert.That(document.textures["logo"], Is.SameAs(panelMaterial.mainTexture));
                Assert.That(document.textures["logo-alias"], Is.SameAs(panelMaterial.mainTexture));
                var variant = document.GetEntityByID("variant").GetComponent<MeshRenderer>().sharedMaterial.mainTexture;
                Assert.That(variant, Is.Not.Null);
                Assert.That(variant, Is.Not.SameAs(panelMaterial.mainTexture));
                Assert.That(requests.ConvertAll(address => address.AbsoluteUri), Is.EqualTo(new[]
                {
                    new Uri(uri, "images/panel.png").AbsoluteUri,
                    new Uri(uri, "images/panel.png#variant").AbsoluteUri
                }));
                var inlineTexture = panelMaterial.mainTexture;
                document.Dispose();
                Assert.That(inlineTexture == null, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(source);
            }
        }
    }
}
