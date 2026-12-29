using System;
using System.Text;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using Orthoverse.DOM.Component;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Orthoverse.Tests
{
    public sealed class NavigationCompatibilityTests
    {
        private static readonly Uri SourceUri = new Uri("https://example.org/exhibit/room.homl");

        [TestCase("", false)]
        [TestCase("; target: _blank", false)]
        [TestCase("; target: _self", true)]
        [TestCase("; target: unknown", true)]
        public void StandaloneSelectionPreservesRelativeUriPlacementAndHistory(string target, bool replace)
        {
            var host = new GameObject("Navigation host");
            try
            {
                var manager = host.AddComponent<DocumentManager>();
                var initialParameter = new object();
                var initialized = 0;
                var renewed = 0;
                var linkReady = 0;
                var placements = 0;
                var reads = 0;
                Container notified = null;
                object receivedParameter = null;
                Uri requested = null;
                manager.ResolvePlacement = (_, _, _, _) =>
                    new Pose(new Vector3(++placements, 2, 3), Quaternion.identity);
                manager.ResourceProvider = (_, uri, kind, _) =>
                {
                    Assert.That(kind, Is.EqualTo(HomlResourceKind.Markup));
                    requested = uri;
                    reads++;
                    return UniTask.FromResult(Encoding.UTF8.GetBytes("<a-scene></a-scene>"));
                };
                manager.setPostInitDocumentDelegate((container, parameter) =>
                {
                    initialized++;
                    notified = container;
                    receivedParameter = parameter;
                });
                manager.setPostRenewDocumentDelegate(container => { renewed++; notified = container; });
                manager.setPostLinkAction(_ => linkReady++);

                var original = manager.OpenMarkupAsync(
                    $"<a-box id='door' shader='geometry-only' link='href: ../next.homl{target}'></a-box>",
                    SourceUri, parameter: initialParameter).GetAwaiter().GetResult();
                var source = original.GetCurrent();
                var entity = source.GetEntityByID("door");
                ((Link)entity.GetComponentBase("link")).linkStart(entity);

                Assert.That(linkReady, Is.EqualTo(1));
                Assert.That(reads, Is.Zero);
                Assert.That(notified, Is.SameAs(original));
                Assert.That(receivedParameter, Is.SameAs(initialParameter));

                entity.OnClickHandler();

                Assert.That(reads, Is.EqualTo(1));
                Assert.That(requested, Is.EqualTo(new Uri("https://example.org/next.homl")));
                Assert.That(notified.GetCurrent().uri, Is.EqualTo(requested));
                Assert.That(initialized, Is.EqualTo(replace ? 1 : 2));
                Assert.That(renewed, Is.EqualTo(replace ? 1 : 0));
                Assert.That(placements, Is.EqualTo(replace ? 1 : 2));
                if (replace)
                {
                    Assert.That(notified, Is.SameAs(original));
                    Assert.That(original.transform.localPosition, Is.EqualTo(new Vector3(1, 2, 3)));
                    var next = original.GetCurrent();
                    original.prev();
                    Assert.That(original.GetCurrent(), Is.SameAs(source));
                    original.next();
                    Assert.That(original.GetCurrent(), Is.SameAs(next));
                }
                else
                {
                    Assert.That(notified, Is.Not.SameAs(original));
                    Assert.That(original.GetCurrent(), Is.SameAs(source));
                    Assert.That(receivedParameter, Is.Null);
                }
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }
    }
}
