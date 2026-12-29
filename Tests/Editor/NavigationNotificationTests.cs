using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using Orthoverse.DOM;
using Orthoverse.DOM.Component;
using Orthoverse.DOM.Entity;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Orthoverse.Tests
{
    public sealed class NavigationNotificationTests
    {
        private const string SubscriberWarning = "A HOML notification subscriber failed.";
        private static readonly Uri Address = new Uri("https://example.org/scene.homl");
        private GameObject host;
        private DocumentManager manager;

        [SetUp]
        public void SetUp()
        {
            host = new GameObject("Notifications host");
            manager = host.AddComponent<DocumentManager>();
            manager.ResolvePlacement = (_, _, _, _) => new Pose(Vector3.zero, Quaternion.identity);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(host);

        [Test]
        public void E01_LegacyAndModernHandlersShareOneSnapshotOfEachNotification()
        {
            var initializations = new List<(Container, object)>();
            var renewals = new List<Container>();
            var links = new List<EntityBase>();
            var lateRenewals = 0;
            var removedCalls = 0;
            postInitDocument removedInit = (_, _) => removedCalls++;
            postRenewDocument removedRenew = _ => removedCalls++;
            postLinkAction removedLink = _ => removedCalls++;

            manager.setPostInitDocumentDelegate((_, _) => throw new Exception("Private initialization details"));
            manager.DocumentInitialized += (container, parameter) => initializations.Add((container, parameter));
            manager.DocumentInitialized += removedInit;
            manager.DocumentInitialized -= removedInit;

            manager.DocumentRenewed += _ =>
            {
                manager.DocumentRenewed += _ => lateRenewals++;
                throw new Exception("Private renewal details");
            };
            manager.setPostRenewDocumentDelegate(container => renewals.Add(container));
            manager.DocumentRenewed += removedRenew;
            manager.DocumentRenewed -= removedRenew;

            manager._postLinkAction = _ => throw new Exception("Private link details");
            manager.LinkReady += entity => links.Add(entity);
            manager.setPostLinkAction(removedLink);
            manager.LinkReady -= removedLink;

            var marker = new object();
            LogAssert.Expect(LogType.Warning, SubscriberWarning);
            var created = manager.OpenMarkupAsync("<a-entity id='door' link='href: next.homl'></a-entity>", Address,
                parameter: marker).GetAwaiter().GetResult();
            Assert.That(initializations, Is.EqualTo(new[] { (created, marker) }));
            Assert.That(renewals, Is.Empty);
            Assert.That(links, Is.Empty);

            var door = created.GetCurrent().GetEntityByID("door");
            LogAssert.Expect(LogType.Warning, SubscriberWarning);
            ((Link)door.GetComponentBase("link")).linkStart(door);
            Assert.That(links, Is.EqualTo(new[] { door }));

            LogAssert.Expect(LogType.Warning, SubscriberWarning);
            var returned = Open(created.GetCurrent());
            Assert.That(returned, Is.SameAs(created));
            Assert.That(returned.GetCurrent().gameObject.activeSelf, Is.True);
            Assert.That(renewals, Is.EqualTo(new[] { created }));
            Assert.That(initializations, Has.Count.EqualTo(1));
            Assert.That(lateRenewals, Is.Zero);
            Assert.That(removedCalls, Is.Zero);
        }

        [TestCase(JavaScriptFaultKind.Start)]
        [TestCase(JavaScriptFaultKind.Update)]
        public void E02_JavaScriptFaultsReportTheCommittedDocumentWithoutRestartingNavigation(JavaScriptFaultKind kind)
        {
            var notifications = new List<(Document, JavaScriptFaultKind)>();
            var navigationRequests = 0;
            var expansions = 0;
            manager.NavigationCompleted += (_, _) => navigationRequests++;
            manager.DocumentInitialized += (_, _) => expansions++;
            manager.JavaScriptFaulted += (_, _, _) => throw new InvalidOperationException("Observer failed");
            Action<Document, JavaScriptFaultKind, Exception> observer = (document, phase, error) =>
            {
                Assert.That(error, Is.TypeOf<InvalidOperationException>());
                notifications.Add((document, phase));
            };
            manager.JavaScriptFaulted += observer;

            var container = Open();
            var first = container.GetCurrent();
            var runtime = new FaultRuntime(kind);
            first.AttachJavaScriptRuntime(runtime);
            LogAssert.Expect(LogType.Warning, $"HOML JavaScript runtime failed during {kind}.");
            LogAssert.Expect(LogType.Warning, SubscriberWarning);
            Tick(first);
            Tick(first);
            Assert.That(notifications, Is.EqualTo(new[] { (first, kind) }));
            Assert.That(runtime.Disposals, Is.EqualTo(1));
            Assert.That(container.GetCurrent(), Is.SameAs(first));
            first.Dispose();
            Assert.That(runtime.Disposals, Is.EqualTo(1));

            manager.JavaScriptFaulted -= observer;
            var second = Open().GetCurrent();
            var cancelledRuntime = new FaultRuntime(kind, cancelled: true);
            second.AttachJavaScriptRuntime(cancelledRuntime);
            Tick(second);
            second.Dispose();
            Assert.That(cancelledRuntime.Disposals, Is.EqualTo(1));
            Assert.That(notifications, Has.Count.EqualTo(1));
            Assert.That(expansions, Is.EqualTo(2));
            Assert.That(navigationRequests, Is.Zero);
        }

        [UnityTest]
        public IEnumerator E02_ManagerTeardownDropsObserversAndDisposesPendingDocuments()
        {
            Object.DestroyImmediate(host);
            yield return new EnterPlayMode();
            var root = new GameObject("Teardown host");
            try
            {
                var local = root.AddComponent<DocumentManager>();
                local.ElementLayerString = "Default";
                local.DocumentLayerString = "Ignore Raycast";
                local.ResolvePlacement = (_, _, _, _) => new Pose(Vector3.zero, Quaternion.identity);
                const string markup = "<a-entity id='door' link='href: next.homl'></a-entity>";
                var source = local.OpenMarkupAsync(markup, Address).GetAwaiter().GetResult().GetCurrent();
                using var pending = local.PrepareMarkupAsync("<script></script>", Address, source, OpenMode.self)
                    .GetAwaiter().GetResult();
                var pendingDocument = pending.Document;
                var runtime = new FaultRuntime(JavaScriptFaultKind.Start);
                pendingDocument.AttachJavaScriptRuntime(runtime);
                var notifications = 0;
                var reads = 0;
                local.ResourceProvider = (_, _, _, _) => { reads++; throw new InvalidOperationException(); };
                local.NavigationCompleted += (_, _) => notifications++;
                var decision = new UniTaskCompletionSource<LinkOutcome>();
                local.NavigationHandler = new DelayedHandler(decision);
                source.GetEntityByID("door").OnClickHandler();
                yield return null;

                Object.Destroy(local);
                var deadline = Time.realtimeSinceStartupAsDouble + 5;
                while ((local != null || pendingDocument != null) && Time.realtimeSinceStartupAsDouble < deadline)
                    yield return null;
                decision.TrySetResult(LinkOutcome.UseDefault);

                Assert.That(local == null, Is.True);
                Assert.That(pendingDocument == null, Is.True);
                Assert.That(runtime.Disposals, Is.EqualTo(1));
                Assert.That(notifications, Is.Zero);
                Assert.That(reads, Is.Zero);
            }
            finally { Object.Destroy(root); }
            yield return new ExitPlayMode();
        }

        private Container Open(Document source = null) => manager.OpenMarkupAsync(
            "<a-entity id='door' link='href: next.homl'></a-entity><script></script>", Address, source, OpenMode.self)
            .GetAwaiter().GetResult();

        private static void Tick(Document document) => typeof(Document)
            .GetMethod("TickScheduledWork", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(document, new object[] { 0d });

        private sealed class FaultRuntime : IHomlJavaScriptRuntime
        {
            private readonly JavaScriptFaultKind kind;
            private readonly bool cancelled;
            internal int Disposals { get; private set; }

            internal FaultRuntime(JavaScriptFaultKind kind, bool cancelled = false)
            {
                this.kind = kind;
                this.cancelled = cancelled;
            }

            public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition) => ThrowOn(JavaScriptFaultKind.Start);
            public void Tick() => ThrowOn(JavaScriptFaultKind.Update);
            public void Dispose() => Disposals++;

            private void ThrowOn(JavaScriptFaultKind phase)
            {
                if (phase == kind)
                    throw cancelled ? new OperationCanceledException() : new InvalidOperationException("Script failed");
            }
        }

        private sealed class DelayedHandler : IHomlNavigationHandler
        {
            private readonly UniTaskCompletionSource<LinkOutcome> decision;
            internal DelayedHandler(UniTaskCompletionSource<LinkOutcome> decision) => this.decision = decision;
            public UniTask<LinkOutcome> NavigateAsync(HomlLinkRequest request, System.Threading.CancellationToken sourceLifetime) =>
                decision.Task;
        }
    }
}
