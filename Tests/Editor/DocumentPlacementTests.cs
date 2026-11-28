using System;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using Orthoverse.DOM;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Orthoverse.Tests
{
    public sealed class DocumentPlacementTests
    {
        [Test]
        public void ProximityRefreshUsesPendingModelBounds()
        {
            var root = new GameObject("Host");
            var viewer = new GameObject("Viewer");
            try
            {
                viewer.transform.position = Vector3.right * 20;
                var manager = root.AddComponent<DocumentManager>();
                manager.ResolvePlacement = (_, _, _, _) => new Pose(Vector3.zero, Quaternion.identity);
                var proximity = root.AddComponent<DocumentProximityController>();
                proximity.Configure(viewer.transform);
                var document = manager.OpenMarkupAsync("<a-scene></a-scene>",
                    new Uri("https://example.org/world.homl")).GetAwaiter().GetResult().GetCurrent();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var paused = typeof(Document).GetProperty("IsProximityPaused", flags);
                Assert.That(paused.GetValue(document), Is.True);

                var model = GameObject.CreatePrimitive(PrimitiveType.Cube);
                model.transform.SetParent(document.transform, false);
                model.transform.localPosition = viewer.transform.position;
                typeof(Document).GetMethod("InvalidateBounds", flags).Invoke(document, null);
                proximity.RefreshNow();

                Assert.That(document.bounds.center, Is.EqualTo(viewer.transform.position));
                Assert.That(paused.GetValue(document), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(viewer);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ProximityUsesWorldBoundsOfRotatedAndScaledContent()
        {
            var root = new GameObject("Host");
            var viewer = new GameObject("Viewer");
            try
            {
                root.transform.localScale = new Vector3(2, 1, 3);
                var manager = root.AddComponent<DocumentManager>();
                manager.ResolvePlacement = (_, _, _, _) =>
                    new Pose(Vector3.zero, Quaternion.Euler(0, 90, 0));
                var proximity = root.AddComponent<DocumentProximityController>();
                proximity.Configure(viewer.transform, wakeDistance: 9, checkIntervalSeconds: 1);

                var uri = new Uri("https://example.org/world.homl");
                viewer.transform.position = new Vector3(0, 0, 31);
                var container = manager.OpenMarkupAsync(
                    @"<body bounds=""center: 0 0 0; size: 20 2 2""></body>", uri).GetAwaiter().GetResult();
                var document = container.GetCurrent();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var paused = typeof(Document).GetProperty("ScriptsArePaused", flags);
                var interval = typeof(Document).GetProperty("EffectiveUpdateInterval", flags);
                var apply = typeof(DocumentProximityController).GetMethod("TryApplyPolicy", flags);
                Assert.That(paused.GetValue(document), Is.False);
                Assert.That(interval.GetValue(document), Is.EqualTo(0d));
                var check = typeof(DocumentProximityController).GetMethod("CheckProximity", flags);
                check.Invoke(proximity, new object[] { 1d });
                viewer.transform.position = new Vector3(0, 0, 43);
                check.Invoke(proximity, new object[] { 1.5d });
                Assert.That(paused.GetValue(document), Is.False);
                check.Invoke(proximity, new object[] { 2d });
                Assert.That(paused.GetValue(document), Is.True);
                viewer.transform.position = new Vector3(0, 0, 31);
                check.Invoke(proximity, new object[] { 3d });
                Assert.That(paused.GetValue(document), Is.False);

                viewer.transform.position = new Vector3(0, 0, 36);
                apply.Invoke(proximity, new object[] { document });
                Assert.That(paused.GetValue(document), Is.False);
                Assert.That(interval.GetValue(document), Is.EqualTo(0.2d));

                viewer.transform.position = new Vector3(0, 0, 43);
                apply.Invoke(proximity, new object[] { document });
                Assert.That(paused.GetValue(document), Is.True);

                viewer.transform.position = new Vector3(0, 0, 40);
                apply.Invoke(proximity, new object[] { document });
                Assert.That(paused.GetValue(document), Is.True);
                viewer.transform.position = new Vector3(0, 0, 38);
                apply.Invoke(proximity, new object[] { document });
                Assert.That(paused.GetValue(document), Is.False);
                viewer.transform.position = new Vector3(0, 0, 40);
                apply.Invoke(proximity, new object[] { document });
                Assert.That(paused.GetValue(document), Is.False);

                viewer.transform.position = new Vector3(0, 0, 43);
                proximity.RefreshNow();
                Assert.That(paused.GetValue(document), Is.True);
                viewer.transform.position = new Vector3(0, 0, 31);
                proximity.RefreshNow();
                Assert.That(paused.GetValue(document), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(viewer);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ProximityUsesCurrentDocumentBoundsBeforeItsFirstUpdate()
        {
            var root = new GameObject("Host");
            try
            {
                var manager = root.AddComponent<DocumentManager>();
                root.AddComponent<DocumentProximityController>().Configure(root.transform);
                var uri = new Uri("https://example.org/world.homl");
                var paused = typeof(Document).GetProperty("ScriptsArePaused", BindingFlags.Instance | BindingFlags.NonPublic);
                var container = manager.OpenMarkupAsync(
                    @"<body bounds=""center: 20 0 0; size: 1 1 1""></body>", uri).GetAwaiter().GetResult();
                var distant = container.GetCurrent();
                Assert.That(paused.GetValue(distant), Is.True);

                manager.OpenMarkupAsync(@"<body bounds=""center: 0 0 0; size: 1 1 1""></body>",
                    uri, distant, OpenMode.self).GetAwaiter().GetResult();
                var nearby = container.GetCurrent();
                Assert.That(paused.GetValue(nearby), Is.False);

                container.prev();
                Assert.That(paused.GetValue(distant), Is.True);
                try
                {
                    var parentChanged = typeof(Container).GetMethod(
                        "OnTransformParentChanged", BindingFlags.Instance | BindingFlags.NonPublic);
                    container.transform.SetParent(null);
                    parentChanged.Invoke(container, null);
                    Assert.That(paused.GetValue(distant), Is.False);
                    distant.SetScriptSchedule(true);
                    container.transform.SetParent(root.transform);
                    parentChanged.Invoke(container, null);
                    container.transform.SetParent(null);
                    parentChanged.Invoke(container, null);
                    Assert.That(paused.GetValue(distant), Is.True);
                }
                finally
                {
                    container.transform.SetParent(root.transform);
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void HistoryLimitEvictsDocumentsWithoutChangingCurrent()
        {
            var root = new GameObject("Host");
            try
            {
                var manager = root.AddComponent<DocumentManager>();
                manager.DefaultHistoryLimit = 3;
                var uri = new Uri("https://example.org/world.homl");
                Container Open(Document previous = null) =>
                    manager.OpenMarkupAsync("<a-scene></a-scene>", uri, previous, OpenMode.self)
                        .GetAwaiter().GetResult();

                var container = Open();
                var first = container.GetCurrent();
                Open(first);
                var second = container.GetCurrent();
                Open(second);
                var third = container.GetCurrent();
                Assert.That(container.HistoryLimit, Is.EqualTo(3));
                container.prev();

                container.HistoryLimit = 1;
                Assert.That(first == null, Is.True);
                Assert.That(third == null, Is.True);
                Assert.That(container.GetCurrent(), Is.SameAs(second));
                Assert.That(second.gameObject.activeSelf, Is.True);
                container.prev();
                container.next();
                Assert.That(container.GetCurrent(), Is.SameAs(second));

                Open(second);
                Assert.That(second == null, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void HostPlacesNewMarkupAndInPlaceNavigationRetainsPose()
        {
            var root = new GameObject("Host");
            try
            {
                root.transform.SetPositionAndRotation(new Vector3(5, 2, -3), Quaternion.Euler(0, 35, 0));
                var manager = root.AddComponent<DocumentManager>();
                var baseUri = new Uri("https://example.org/exhibit/main.homl");
                var pose = new Pose(new Vector3(1, 2, 3), Quaternion.Euler(10, 20, 0));
                var marker = new object();
                int placements = 0;
                manager.ResolvePlacement = (document, source, origin, parameter) =>
                {
                    placements++;
                    Assert.That(parameter, Is.SameAs(marker));
                    Assert.That(source, Is.Null);
                    Assert.That(origin, Is.EqualTo(Vector3.zero));
                    Assert.That(document.uri, Is.EqualTo(baseUri));
                    Assert.That(document.gameObject.activeSelf, Is.False);
                    return pose;
                };

                var container = manager.OpenMarkupAsync("<a-scene></a-scene>", baseUri, parameter: marker)
                    .GetAwaiter().GetResult();
                var previous = container.GetCurrent();
                var nextBase = new Uri(baseUri, "next.homl");
                var updated = manager.OpenMarkupAsync("<a-scene></a-scene>", nextBase, previous, OpenMode.self)
                    .GetAwaiter().GetResult();

                Assert.That(updated, Is.SameAs(container));
                Assert.That(placements, Is.EqualTo(1));
                Assert.That(container.transform.parent, Is.SameAs(root.transform));
                Assert.That(container.transform.localPosition, Is.EqualTo(pose.position));
                Assert.That(Quaternion.Angle(container.transform.localRotation, pose.rotation), Is.LessThan(0.001f));
                Assert.That(previous.gameObject.activeSelf, Is.False);
                Assert.That(container.GetCurrent().uri, Is.EqualTo(nextBase));

                container.prev();
                Assert.That(container.GetCurrent(), Is.SameAs(previous));
                Assert.That(previous.gameObject.activeSelf, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void CanceledOpenDoesNotInvokePlacementOrCreateAContainer()
        {
            var root = new GameObject("Host");
            try
            {
                var manager = root.AddComponent<DocumentManager>();
                manager.ResolvePlacement = (_, _, _, _) => throw new AssertionException("Unexpected placement");
                var token = new CancellationToken(true);
                Assert.Catch<OperationCanceledException>(() =>
                    manager.OpenMarkupAsync("<a-scene></a-scene>", new Uri("https://example.org/exhibit.homl"),
                        cancellationToken: token).GetAwaiter().GetResult());
                Assert.That(root.transform.childCount, Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
