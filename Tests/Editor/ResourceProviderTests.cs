using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Orthoverse.Tests
{
    public sealed class ResourceProviderTests
    {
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
                                </a-assets><a-scene id=""scene""></a-scene>"));
                        case HomlResourceKind.Texture:
                            return UniTask.FromResult(png);
                        case HomlResourceKind.Asset:
                            return UniTask.FromResult(new byte[] { 2, 4 });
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
                    (HomlResourceKind.Asset, new Uri(uri, "object.glb"))
                }));
                Assert.That(document.GetEntityByID("scene"), Is.Not.Null);
                Assert.That(document.textures["paint"].width, Is.EqualTo(1));
                Assert.That(document.textures["paint"].isReadable, Is.False);
                Assert.That(document.assetItems["model"], Is.EqualTo(new byte[] { 2, 4 }));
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

        [Test]
        public void ModelAndItsExternalBufferUseTheSameProvider()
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
                    if (kind == HomlResourceKind.Model)
                    {
                        const string gltf = @"{ ""asset"": { ""version"": ""2.0"" },
                            ""buffers"": [{ ""uri"": ""mesh.bin"", ""byteLength"": 12 }] }";
                        return UniTask.FromResult(Encoding.UTF8.GetBytes(gltf));
                    }

                    throw new UnauthorizedAccessException("Model dependency rejected");
                };

                var document = manager.OpenMarkupAsync(
                    @"<a-gltf-model id=""model"" src=""assets/model.gltf""></a-gltf-model>", uri)
                    .GetAwaiter().GetResult().GetCurrent();
                var entity = document.GetEntityByID("model");
                LogAssert.Expect(LogType.Exception, new Regex("UnauthorizedAccessException: Model dependency rejected"));
                entity.event_start.Invoke(entity);
                Assert.That(requests, Is.EqualTo(new[]
                {
                    (HomlResourceKind.Model, new Uri(uri, "assets/model.gltf")),
                    (HomlResourceKind.ModelDependency, new Uri(uri, "assets/mesh.bin"))
                }));
                Assert.That(entity.transform.childCount, Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }
    }
}
