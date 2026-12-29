using System;
using NUnit.Framework;
using Orthoverse.DOM.Entity;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Orthoverse.Tests
{
    public sealed class PlanarPrimitiveTests
    {
        [Test]
        public void RingTagMapsRadiiSegmentsAndSweep()
        {
            const string source = @"<a-ring id=""default"" shader=""geometry-only""></a-ring>
                <a-ring id=""partial"" shader=""geometry-only"" radius-inner=""1"" radius-outer=""2""
                    segments-theta=""4"" segments-phi=""2"" theta-start=""90"" theta-length=""90""></a-ring>";
            var document = Parser.getInstance().parse(new Uri("https://example.org/rings.homl"), source)
                .GetAwaiter().GetResult();
            try
            {
                var fullRing = document.GetEntityByID("default");
                var partialRing = document.GetEntityByID("partial");
                Assert.That(fullRing, Is.TypeOf<ARing>());
                var fullMesh = fullRing.GetComponent<MeshFilter>().sharedMesh;
                var partialMesh = partialRing.GetComponent<MeshFilter>().sharedMesh;

                Assert.That(fullMesh.vertexCount, Is.EqualTo(33 * 11));
                Assert.That(fullMesh.vertices[0].magnitude, Is.EqualTo(0.8f).Within(0.001f));
                Assert.That(fullMesh.bounds.extents.x, Is.EqualTo(1.2f).Within(0.001f));
                Assert.That(partialMesh.vertexCount, Is.EqualTo(5 * 3));
                Assert.That(partialMesh.vertices[0].y, Is.EqualTo(1).Within(0.001f));
                Assert.That(partialMesh.bounds.min.x, Is.EqualTo(-2).Within(0.001f));
                Assert.That(partialMesh.bounds.max.y, Is.EqualTo(2).Within(0.001f));
            }
            finally
            {
                document.Dispose();
            }
        }

        [Test]
        public void TriangleTagMapsItsThreeVertices()
        {
            // The geometry-only shader name leaves the test independent of the host's render pipeline.
            const string source = @"<a-triangle id=""shape"" shader=""geometry-only""
                vertex-a=""0 2 0"" vertex-b=""-1 0 0"" vertex-c=""1 0 0""></a-triangle>";
            var document = Parser.getInstance().parse(new Uri("https://example.org/triangle.homl"), source)
                .GetAwaiter().GetResult();
            try
            {
                var entity = document.GetEntityByID("shape");
                Assert.That(entity, Is.TypeOf<ATriangle>());
                var mesh = entity.GetComponent<MeshFilter>().sharedMesh;
                Assert.That(mesh.vertices, Is.EqualTo(new[]
                {
                    new Vector3(0, 2, 0), new Vector3(-1, 0, 0), new Vector3(1, 0, 0)
                }));
                Assert.That(mesh.triangles.Length, Is.EqualTo(3));
            }
            finally
            {
                document.Dispose();
            }
        }

        [Test]
        public void DisposingInactiveDocumentReleasesItsMesh()
        {
            const string source = @"<a-triangle id=""triangle"" shader=""geometry-only""></a-triangle>";
            var document = Parser.getInstance().parse(new Uri("https://example.org/triangle.homl"), source)
                .GetAwaiter().GetResult();
            Mesh mesh = null;
            try
            {
                mesh = document.GetEntityByID("triangle").GetComponent<MeshFilter>().sharedMesh;
                Assert.That(mesh, Is.Not.Null);
                Assert.That(document.gameObject.activeSelf, Is.False);
                document.Dispose();
                Assert.That(mesh == null, Is.True, "Runtime mesh should be destroyed with its document.");
            }
            finally
            {
                if (document != null)
                    document.Dispose();
                if (mesh != null)
                    Object.DestroyImmediate(mesh);
            }
        }
    }
}
