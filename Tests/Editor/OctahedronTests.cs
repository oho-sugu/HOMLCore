using System;
using NUnit.Framework;
using Orthoverse.DOM.Entity;
using UnityEngine;

namespace Orthoverse.Tests
{
    public sealed class OctahedronTests
    {
        [Test]
        public void ParserBuildsFlatAndSubdividedOctahedra()
        {
            const string markup = @"<a-octahedron id=""plain"" shader=""geometry-only""></a-octahedron>
                <a-octahedron id=""rounded"" shader=""geometry-only"" radius=""2"" detail=""1""></a-octahedron>";
            var document = Parser.getInstance().parse(new Uri("https://example.org/octahedra.homl"), markup)
                .GetAwaiter().GetResult();
            try
            {
                var plain = document.GetEntityByID("plain");
                var rounded = document.GetEntityByID("rounded");
                Assert.That(plain, Is.TypeOf<AOctahedron>());
                var flatMesh = plain.GetComponent<MeshFilter>().sharedMesh;
                var mesh = rounded.GetComponent<MeshFilter>().sharedMesh;
                Assert.That(flatMesh.triangles.Length, Is.EqualTo(24));
                Assert.That(flatMesh.normals[0], Is.EqualTo(flatMesh.normals[1]));
                Assert.That(mesh.triangles.Length, Is.EqualTo(96));
                Assert.That(mesh.bounds.size, Is.EqualTo(Vector3.one * 4));
                Assert.That(rounded.GetComponent<BoxCollider>().size, Is.EqualTo(mesh.bounds.size));

                var vertices = mesh.vertices;
                foreach (var vertex in vertices)
                    Assert.That(vertex.magnitude, Is.EqualTo(2).Within(0.0001f));
                var indices = mesh.triangles;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var a = vertices[indices[i]];
                    var b = vertices[indices[i + 1]];
                    var c = vertices[indices[i + 2]];
                    Assert.That(Vector3.Dot(Vector3.Cross(b - a, c - a), a + b + c), Is.Positive);
                }
            }
            finally
            {
                document.Dispose();
            }
        }
    }
}
