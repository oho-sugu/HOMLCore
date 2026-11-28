using System;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Orthoverse.Tests
{
    public sealed class MaterialTests
    {
        [Test]
        public void DefaultFlatAndStandardUseDifferentShaders()
        {
            const string source = @"<a-circle id=""flat"" shader=""flat"" color=""#0F0""></a-circle>
                <a-circle id=""lit""></a-circle>";
            var document = Parser.getInstance().parse(new Uri("https://example.org/materials.homl"), source)
                .GetAwaiter().GetResult();
            try
            {
                var flat = document.GetEntityByID("flat").GetComponent<MeshRenderer>().sharedMaterial;
                var lit = document.GetEntityByID("lit").GetComponent<MeshRenderer>().sharedMaterial;
                Assert.That(flat.shader, Is.Not.SameAs(lit.shader));
                var color = flat.HasProperty("_BaseColor") ? flat.GetColor("_BaseColor") : flat.GetColor("_Color");
                Assert.That(color, Is.EqualTo(Color.green));
            }
            finally
            {
                document.Dispose();
            }
        }

        [Test]
        public void HostTemplateIsClonedAndSurvivesDocumentDisposal()
        {
            var host = new GameObject("HOML material host");
            var template = new UnityEngine.Material(Shader.Find("Unlit/Color")) { color = Color.blue };
            try
            {
                var manager = host.AddComponent<DocumentManager>();
                manager.FlatMaterialTemplate = template;
                var container = manager.OpenMarkupAsync(
                    @"<a-circle id=""shape"" shader=""flat"" color=""#F00""></a-circle>",
                    new Uri("https://example.org/materials.homl")).GetAwaiter().GetResult();
                var document = container.GetCurrent();
                var material = document.GetEntityByID("shape").GetComponent<MeshRenderer>().sharedMaterial;
                Assert.That(material, Is.Not.SameAs(template));
                Assert.That(material.shader, Is.SameAs(template.shader));
                Assert.That(material.color, Is.EqualTo(Color.red));
                Assert.That(template.color, Is.EqualTo(Color.blue));
                document.Dispose();
                Assert.That(material == null, Is.True);
                Assert.That(template != null, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(template);
            }
        }
    }
}
