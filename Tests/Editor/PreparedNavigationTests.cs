using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using Orthoverse.DOM;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Orthoverse.Tests
{
    public sealed class PreparedNavigationTests
    {
        private static readonly Uri Address = new Uri("https://example.org/gallery/room.homl");
        private const string Markup = "<a-scene></a-scene>";
        private const BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;
        private GameObject host;
        private DocumentManager manager;

        [SetUp]
        public void SetUp()
        {
            host = new GameObject("Prepared navigation host");
            manager = host.AddComponent<DocumentManager>();
            manager.ResolvePlacement = (_, _, _, _) => new Pose(Vector3.one, Quaternion.identity);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(host);

        [Test]
        public void P01_PreparationsStayInactiveAndTransferOwnershipOnce()
        {
            var notifications = 0;
            manager.setPostInitDocumentDelegate((_, _) => notifications++);
            var abandoned = Prepare(markup: "<a-entity id='link' link='href: next.homl'></a-entity><script></script>");
            var abandonedDocument = abandoned.Document;
            var runtime = new Runtime();
            abandonedDocument.AttachJavaScriptRuntime(runtime);
            var inputCalls = 0;
            var entity = abandonedDocument.GetEntityByID("link");
            entity.event_click += () => inputCalls++;
            entity.OnClickHandler();
            Tick(abandonedDocument);
            Assert.That(runtime.Starts, Is.Zero);
            Assert.That(inputCalls, Is.Zero);
            Assert.That(abandonedDocument.gameObject.activeSelf, Is.False);
            Assert.That(host.transform.childCount, Is.Zero);
            Assert.That(notifications, Is.Zero);
            abandoned.Dispose();
            abandoned.Dispose();
            Assert.That(abandonedDocument == null, Is.True);
            Assert.That(runtime.Disposals, Is.EqualTo(1));
            Assert.Throws<InvalidOperationException>(() => abandoned.Commit());

            using var prepared = Prepare(markup: "<script></script>");
            var document = prepared.Document;
            var committedRuntime = new Runtime();
            document.AttachJavaScriptRuntime(committedRuntime);
            var container = prepared.Commit();
            prepared.Dispose();
            Assert.That(container.GetCurrent(), Is.SameAs(document));
            Assert.That(document.gameObject.activeSelf, Is.True);
            Assert.That(notifications, Is.EqualTo(1));
            Assert.Throws<InvalidOperationException>(() => prepared.Commit());
            Tick(document);
            Assert.That(committedRuntime.Starts, Is.EqualTo(1));
        }

        [Test]
        public void P02_CancellationDuringReadAndAfterPreparationPreservesTheCurrentDocument()
        {
            var container = Open();
            var source = container.GetCurrent();
            var wait = new UniTaskCompletionSource<byte[]>();
            manager.ResourceProvider = (_, _, _, _) => wait.Task;
            using var duringRead = new CancellationTokenSource();
            var opening = manager.OpenAsync(source, "next.homl", OpenMode.self, cancellationToken: duringRead.Token);
            duringRead.Cancel();
            wait.TrySetResult(Encoding.UTF8.GetBytes(Markup));
            Assert.Catch<OperationCanceledException>(() => opening.GetAwaiter().GetResult());

            using var afterPrepare = new CancellationTokenSource();
            using var prepared = Prepare(source, afterPrepare.Token);
            var document = prepared.Document;
            afterPrepare.Cancel();
            Assert.Catch<OperationCanceledException>(() => prepared.Commit());
            Assert.That(document == null, Is.True);
            Assert.That(container.GetCurrent(), Is.SameAs(source));
            Assert.That(source.gameObject.activeSelf, Is.True);
        }

        [Test]
        public void P02_CancellationDuringStagedActivationRollsBackBeforeOwnershipTransfer()
        {
            var container = Open();
            var previous = container.GetCurrent();
            using var cancel = new CancellationTokenSource();
            using var prepared = Prepare(previous, cancel.Token);
            var document = prepared.Document;
            SetFailure(container, _ => cancel.Cancel());

            Assert.Catch<OperationCanceledException>(() => prepared.Commit());

            Assert.That(document == null, Is.True);
            Assert.That(container.GetCurrent(), Is.SameAs(previous));
            Assert.That(previous.gameObject.activeSelf, Is.True);
        }

        [UnityTest]
        public IEnumerator P02_WorkerThreadCancellationReleasesAnUncommittedDocument()
        {
            Object.DestroyImmediate(host);
            yield return new EnterPlayMode();
            var root = new GameObject("Preparation cancellation host");
            try
            {
                var local = root.AddComponent<DocumentManager>();
                local.ElementLayerString = "Default";
                local.DocumentLayerString = "Ignore Raycast";
                local.ResolvePlacement = (_, _, _, _) => new Pose(Vector3.zero, Quaternion.identity);
                var container = local.OpenMarkupAsync(Markup, Address).GetAwaiter().GetResult();
                var source = container.GetCurrent();
                using var cancel = new CancellationTokenSource();
                using var preparation = local.PrepareMarkupAsync(Markup, Address, source, OpenMode.self,
                    cancellationToken: cancel.Token).GetAwaiter().GetResult();
                var pending = preparation.Document;
                var signal = Task.Run(cancel.Cancel);
                var deadline = Time.realtimeSinceStartupAsDouble + 5;

                while ((!signal.IsCompleted || pending != null) && Time.realtimeSinceStartupAsDouble < deadline)
                    yield return null;

                Assert.That(signal.Status, Is.EqualTo(TaskStatus.RanToCompletion));
                Assert.That(pending == null, Is.True);
                Assert.That(container.GetCurrent(), Is.SameAs(source));
                Assert.That(source.gameObject.activeSelf, Is.True);
            }
            finally { Object.Destroy(root); }
            yield return new ExitPlayMode();
        }

        [TestCase(true)]
        [TestCase(false)]
        public void P02_DestroyedOwnersCannotBeRecreatedByCommit(bool destroyManager)
        {
            var container = Open();
            using var prepared = Prepare(container.GetCurrent());
            var document = prepared.Document;
            if (destroyManager)
                Object.DestroyImmediate(manager);
            else
                container.Dispose();

            Assert.Catch<OperationCanceledException>(() => prepared.Commit());
            Assert.That(document == null, Is.True);
            Assert.That(host.transform.childCount, Is.EqualTo(destroyManager ? 1 : 0));
        }

        [Test]
        public void P03_SetupAndStagedActivationFailuresLeaveTheOldDocumentVisible()
        {
            manager.DefaultHistoryLimit = 1;
            var container = Open(markup: "<script></script>");
            var previous = container.GetCurrent();
            var runtime = new Runtime();
            previous.AttachJavaScriptRuntime(runtime);
            var renewals = 0;
            manager.setPostRenewDocumentDelegate(_ => renewals++);

            Document failedSetup = null;
            Assert.Throws<InvalidOperationException>(() =>
            {
                using var prepared = Prepare(previous);
                failedSetup = prepared.Document;
                // The prepared markup has no script, so runtime configuration is rejected.
                prepared.Document.AttachJavaScriptRuntime(runtime);
            });
            Assert.That(failedSetup == null, Is.True);
            Assert.That(container.GetCurrent(), Is.SameAs(previous));
            Assert.That(previous.gameObject.activeSelf, Is.True);
            Assert.That(renewals, Is.Zero);

            using var failed = Prepare(previous);
            var staged = failed.Document;
            SetFailure(container, active =>
            {
                Assert.That(active.gameObject.activeSelf, Is.True);
                Assert.That(container.GetCurrent(), Is.SameAs(previous));
                throw new InvalidOperationException("Injected activation failure");
            });
            Assert.That(Assert.Throws<InvalidOperationException>(() => failed.Commit()).Message,
                Is.EqualTo("Injected activation failure"));
            Assert.That(staged == null, Is.True);
            Assert.That(container.GetCurrent(), Is.SameAs(previous));
            Assert.That(previous.gameObject.activeSelf, Is.True);
            Assert.That(renewals, Is.Zero);
            Assert.That(runtime.Disposals, Is.Zero);
            Assert.Throws<InvalidOperationException>(() => failed.Commit());

            SetFailure(container, null);
            Assert.That(Open(previous), Is.SameAs(container));
            Assert.That(previous == null, Is.True);
            Assert.That(runtime.Disposals, Is.EqualTo(1));
            Assert.That(renewals, Is.EqualTo(1));
        }

        [Test]
        public void P04_FailedReplacementPreservesForwardHistory()
        {
            var container = Open();
            Open(container.GetCurrent());
            var b = container.GetCurrent();
            Open(b);
            var c = container.GetCurrent();
            container.prev();
            SetFailure(container, _ => throw new InvalidOperationException("Injected activation failure"));
            Assert.Throws<InvalidOperationException>(() => Open(b));
            container.next();
            Assert.That(container.GetCurrent(), Is.SameAs(c));
            container.prev();
            SetFailure(container, null);

            Open(b);
            var d = container.GetCurrent();
            container.next();
            Assert.That(container.GetCurrent(), Is.SameAs(d));
            Assert.That(c == null, Is.True);
            container.prev();
            Assert.That(container.GetCurrent(), Is.SameAs(b));
        }

        [Test]
        public void P05_RequestOrderAndHistoryRoundTripsInvalidateOnlyStaleReplacements()
        {
            var container = Open();
            var source = container.GetCurrent();
            var independent = Open();
            using var other = Prepare(independent.GetCurrent());
            var slow = new UniTaskCompletionSource<byte[]>();
            var fast = new UniTaskCompletionSource<byte[]>();
            manager.ResourceProvider = (_, uri, _, _) => uri.AbsolutePath.EndsWith("slow.homl") ? slow.Task : fast.Task;
            var slowOpen = manager.OpenAsync(source, "slow.homl", OpenMode.self);
            var fastOpen = manager.OpenAsync(source, "fast.homl", OpenMode.self);
            fast.TrySetResult(Encoding.UTF8.GetBytes(Markup));
            Assert.That(fastOpen.GetAwaiter().GetResult(), Is.SameAs(container));
            slow.TrySetResult(Encoding.UTF8.GetBytes(Markup));
            Assert.Catch<OperationCanceledException>(() => slowOpen.GetAwaiter().GetResult());
            Assert.That(container.GetCurrent().uri, Is.EqualTo(new Uri(Address, "fast.homl")));

            var current = container.GetCurrent();
            using var outdated = Prepare(current);
            container.prev();
            container.next();
            Assert.That(container.GetCurrent(), Is.SameAs(current));
            Assert.Catch<OperationCanceledException>(() => outdated.Commit());
            Assert.That(other.Commit(), Is.SameAs(independent));
        }

        [Test]
        public void P06_BlankPlacementFailureAndLegacyOpenPreserveTheExistingContract()
        {
            var original = Open();
            var previous = original.GetCurrent();
            manager.ResolvePlacement = (_, _, _, _) => throw new InvalidOperationException("Placement failed");
            using var pending = Prepare();
            var staged = pending.Document;
            Assert.Throws<InvalidOperationException>(() => pending.Commit());
            Assert.That(staged == null, Is.True);
            Assert.That(host.transform.childCount, Is.EqualTo(1));
            Assert.That(original.GetCurrent(), Is.SameAs(previous));

            var reads = new List<(HomlResourceKind, Uri)>();
            manager.ResourceProvider = (_, uri, kind, _) =>
            {
                reads.Add((kind, uri));
                return UniTask.FromResult(kind == HomlResourceKind.Markup
                    ? Encoding.UTF8.GetBytes("<a-assets><a-asset-item id='asset' src='asset.bin'></a-asset-item></a-assets>")
                    : new byte[] { 1 });
            };
            manager.open(previous, "next.homl", OpenMode.self, null);
            Assert.That(original.GetCurrent().uri, Is.EqualTo(new Uri(Address, "next.homl")));
            Assert.That(original.transform.localPosition, Is.EqualTo(Vector3.one));
            Assert.That(reads, Is.EqualTo(new[]
            {
                (HomlResourceKind.Markup, new Uri(Address, "next.homl")),
                (HomlResourceKind.Asset, new Uri(Address, "asset.bin"))
            }));
        }

        [UnityTest]
        public IEnumerator P06_StandaloneHttpErrorsUseConfiguredPrefabs()
        {
            Object.DestroyImmediate(host);
            yield return new EnterPlayMode();
            yield return UniTask.ToCoroutine(async () =>
            {
                var root = new GameObject("404 host");
                var prefab = new GameObject("Not found marker");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    var local = root.AddComponent<DocumentManager>();
                    local.ElementLayerString = "Default";
                    local.DocumentLayerString = "Ignore Raycast";
                    local.ResolvePlacement = (_, _, _, _) => new Pose(Vector3.zero, Quaternion.identity);
                    var listener = new TcpListener(IPAddress.Loopback, 0);
                    listener.Start();
                    try
                    {
                        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                        var reply = ReplyWithStatus(listener, "404 Not Found");
                        local.Cube404 = prefab;
                        var container = await local.OpenAsync(null, $"http://127.0.0.1:{port}/missing", OpenMode.blank,
                            cancellationToken: timeout.Token);
                        await reply;
                        Assert.That(container.GetCurrent().transform.Find("Not found marker(Clone)"), Is.Not.Null);

                        local.Cube404 = null;
                        var source = container.GetCurrent();
                        reply = ReplyWithStatus(listener, "404 Not Found");
                        try
                        {
                            await local.OpenAsync(source, "missing", OpenMode.self, cancellationToken: timeout.Token);
                            Assert.Fail("Opening a missing document without a prefab should fail.");
                        }
                        catch (UnityWebRequestException error)
                        {
                            Assert.That(error.ResponseCode, Is.EqualTo(404));
                        }
                        await reply;
                        Assert.That(container.GetCurrent(), Is.SameAs(source));

                        local.CubeError = prefab;
                        reply = ReplyWithStatus(listener, "500 Internal Server Error");
                        await local.OpenAsync(source, "error", OpenMode.self, cancellationToken: timeout.Token);
                        await reply;
                        Assert.That(container.GetCurrent().transform.Find("Not found marker(Clone)"), Is.Not.Null);
                    }
                    finally { listener.Stop(); }
                }
                finally
                {
                    Object.Destroy(root);
                    Object.Destroy(prefab);
                }
            });
            yield return new ExitPlayMode();
        }

        private static async Task ReplyWithStatus(TcpListener listener, string status)
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var request = new byte[4096];
            await stream.ReadAsync(request, 0, request.Length);
            var reply = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(reply, 0, reply.Length);
        }

        private Container Open(Document source = null, string markup = Markup) =>
            manager.OpenMarkupAsync(markup, Address, source, OpenMode.self).GetAwaiter().GetResult();

        private PreparedDocument Prepare(Document source = null, CancellationToken token = default, string markup = Markup) =>
            manager.PrepareMarkupAsync(markup, Address, source, OpenMode.self, cancellationToken: token)
                .GetAwaiter().GetResult();

        private static void SetFailure(Container container, Action<Document> callback) =>
            typeof(Container).GetProperty("AfterStagedActivation", Internal).SetValue(container, callback);

        private static void Tick(Document document) =>
            typeof(Document).GetMethod("TickScheduledWork", Internal).Invoke(document, new object[] { 0d });

        private sealed class Runtime : IHomlJavaScriptRuntime
        {
            internal int Starts { get; private set; }
            internal int Disposals { get; private set; }
            public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition) => Starts++;
            public void Tick() { }
            public void Dispose() => Disposals++;
        }
    }
}
