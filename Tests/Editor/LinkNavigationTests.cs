using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using Orthoverse.DOM;
using Orthoverse.DOM.Component;
using Orthoverse.DOM.Entity;
using Orthoverse.Interaction;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Orthoverse.Tests
{
    public sealed class LinkNavigationTests
    {
        private static readonly Uri BaseUri = new Uri("https://example.org/scene/index.homl");
        private const string Markup = "<a-entity id='door' link='href: ../next.homl; target: custom'></a-entity>" +
            "<a-entity id='plain'></a-entity><script></script>";
        private GameObject host;
        private DocumentManager manager;
        private int reads;

        [SetUp]
        public void SetUp()
        {
            reads = 0;
            host = new GameObject("Navigation host");
            manager = host.AddComponent<DocumentManager>();
            manager.ResolvePlacement = (_, _, _, _) => new Pose(Vector3.zero, Quaternion.identity);
            manager.ResourceProvider = (_, _, _, _) =>
            {
                reads++;
                return UniTask.FromResult(Encoding.UTF8.GetBytes("<a-scene></a-scene>"));
            };
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(host);

        [TestCase(LinkPolicy.Standalone, null, LinkOutcome.Handled, 1)]
        [TestCase(LinkPolicy.HostRequired, null, LinkOutcome.Denied, 0)]
        [TestCase(LinkPolicy.Standalone, "UseDefault", LinkOutcome.Handled, 1)]
        [TestCase(LinkPolicy.HostRequired, "UseDefault", LinkOutcome.Denied, 0)]
        [TestCase(LinkPolicy.Standalone, "Handled", LinkOutcome.Handled, 0)]
        [TestCase(LinkPolicy.HostRequired, "Handled", LinkOutcome.Handled, 0)]
        [TestCase(LinkPolicy.Standalone, "Denied", LinkOutcome.Denied, 0)]
        [TestCase(LinkPolicy.HostRequired, "Denied", LinkOutcome.Denied, 0)]
        [TestCase(LinkPolicy.Standalone, "Cancelled", LinkOutcome.Cancelled, 0)]
        [TestCase(LinkPolicy.HostRequired, "Cancelled", LinkOutcome.Cancelled, 0)]
        [TestCase(LinkPolicy.Standalone, "Failed", LinkOutcome.Failed, 0)]
        [TestCase(LinkPolicy.HostRequired, "Failed", LinkOutcome.Failed, 0)]
        [TestCase(LinkPolicy.Standalone, "exception", LinkOutcome.Failed, 0)]
        [TestCase(LinkPolicy.HostRequired, "exception", LinkOutcome.Failed, 0)]
        [TestCase(LinkPolicy.Standalone, "cancellation", LinkOutcome.Cancelled, 0)]
        [TestCase(LinkPolicy.HostRequired, "cancellation", LinkOutcome.Cancelled, 0)]
        public void N01_DefaultIsOnlyUsedWhenPermitted(LinkPolicy policy, string response, LinkOutcome expected,
            int expectedReads)
        {
            manager.NavigationPolicy = policy;
            if (response != null)
                manager.NavigationHandler = new Handler((_, _) => response switch
                {
                    "exception" => throw new InvalidOperationException("https://example.org/?token=fixture-secret"),
                    "cancellation" => throw new OperationCanceledException(),
                    _ => UniTask.FromResult(Enum.Parse<LinkOutcome>(response))
                });
            var outcomes = new List<LinkOutcome>();
            manager.NavigationCompleted += (_, outcome) => outcomes.Add(outcome);
            var container = Open();
            var source = container.GetCurrent();

            source.GetEntityByID("door").OnClickHandler();

            Assert.That(outcomes, Is.EqualTo(new[] { expected }));
            Assert.That(reads, Is.EqualTo(expectedReads));
            if (expectedReads == 0)
                Assert.That(container.GetCurrent(), Is.SameAs(source));
        }

        [Test]
        public void N02_AllSelectionEntrypointsSendOneRequest()
        {
            var requests = new List<HomlLinkRequest>();
            manager.NavigationPolicy = LinkPolicy.HostRequired;
            manager.NavigationHandler = new Handler((request, _) =>
            {
                requests.Add(request);
                return UniTask.FromResult(LinkOutcome.Handled);
            });
            var source = Open().GetCurrent();
            var entity = source.GetEntityByID("door");
            var link = (Link)entity.GetComponentBase("link");
            link.linkStart(entity);
            Assert.That(requests, Is.Empty);

            host.AddComponent<BeamInteraction>().SetPointerTarget(1, entity, select: true);
            entity.OnClickHandler();
            link.linkAction();

            Assert.That(requests, Has.Count.EqualTo(3));
            var ids = new HashSet<string>();
            foreach (var request in requests)
            {
                Assert.That(request.SourceDocument, Is.SameAs(source));
                Assert.That(request.BaseUri, Is.EqualTo(BaseUri));
                Assert.That(request.SourceEntityId, Is.EqualTo("door"));
                Assert.That(request.RawHref, Is.EqualTo("../next.homl"));
                Assert.That(request.RawTarget, Is.EqualTo("custom"));
                Assert.That(ids.Add(request.RequestId), Is.True);
            }
            Assert.That(reads, Is.Zero);
        }

        [TestCase("../next.homl")]
        [TestCase("")]
        public void N03_HostRequiredConsumesLinksBeforeADeferredDecision(string href)
        {
            var decision = new UniTaskCompletionSource<LinkOutcome>();
            manager.NavigationPolicy = LinkPolicy.HostRequired;
            manager.NavigationHandler = new Handler((request, _) =>
            {
                Assert.That(request.RawTarget, Is.Null);
                return decision.Task;
            });
            var document = Open(Markup.Replace("../next.homl; target: custom", href)).GetCurrent();
            var runtime = new ClickRuntime();
            document.AttachJavaScriptRuntime(runtime);
            var entity = document.GetEntityByID("door");
            var plain = document.GetEntityByID("plain");
            var clicks = 0;
            entity.event_click += () => clicks++;
            var beam = host.AddComponent<BeamInteraction>();
            beam.AuthorizeJavaScriptClick = _ => true;
            beam.SetPointerTarget(1, entity, select: true);
            Assert.That(clicks, Is.Zero);
            Assert.That(runtime.Deliver, Is.Null);
            decision.TrySetResult(LinkOutcome.Denied);
            Assert.That(clicks, Is.Zero);
            Assert.That(runtime.Deliver, Is.Null);
            Assert.That(reads, Is.Zero);

            plain.OnClickHandler();
            Assert.That(runtime.Deliver, Is.Null);
            beam.SetPointerTarget(1, plain, select: true);
            Assert.That(runtime.Deliver(), Is.True);
            beam.SetPointerTarget(1, plain, select: true);
            beam.AuthorizeJavaScriptClick = _ => false;
            Assert.That(runtime.Deliver(), Is.False);
        }

        [Test]
        public void N04_HostCanOpenMarkupWithoutReenteringNavigation()
        {
            manager.NavigationPolicy = LinkPolicy.HostRequired;
            manager.DefaultHistoryLimit = 1;
            var container = Open();
            var source = container.GetCurrent();
            var requests = 0;
            var renewals = 0;
            LinkOutcome? outcome = null;
            manager.setPostRenewDocumentDelegate(_ => renewals++);
            manager.NavigationCompleted += (_, result) => outcome = result;
            manager.NavigationHandler = new Handler(async (request, token) =>
            {
                requests++;
                await manager.OpenMarkupAsync("<a-scene></a-scene>", BaseUri, request.SourceDocument,
                    OpenMode.self, cancellationToken: token);
                return LinkOutcome.Handled;
            });

            source.GetEntityByID("door").OnClickHandler();

            Assert.That(requests, Is.EqualTo(1));
            Assert.That(renewals, Is.EqualTo(1));
            Assert.That(outcome, Is.EqualTo(LinkOutcome.Handled));
            Assert.That(source == null, Is.True);
            Assert.That(reads, Is.Zero);
        }

        [Test]
        public void N05_LateDefaultCannotOpenFromAClosedSource()
        {
            var decision = new UniTaskCompletionSource<LinkOutcome>();
            var tokenSeen = default(CancellationToken);
            LinkOutcome? outcome = null;
            manager.NavigationCompleted += (_, result) => outcome = result;
            manager.NavigationHandler = new Handler((_, token) =>
            {
                tokenSeen = token;
                return decision.Task;
            });
            var source = Open(Markup.Replace("../next.homl", "next.homl?token=fixture-secret")).GetCurrent();
            var loggedSecrets = 0;
            Application.LogCallback capture = (message, trace, _) =>
            {
                if (message.Contains("fixture-secret") || trace.Contains("fixture-secret"))
                    loggedSecrets++;
            };
            Application.logMessageReceived += capture;
            try
            {
                source.GetEntityByID("door").OnClickHandler();
                source.Dispose();
                Assert.That(tokenSeen.IsCancellationRequested, Is.True);
                decision.TrySetResult(LinkOutcome.UseDefault);
                Assert.That(outcome, Is.EqualTo(LinkOutcome.Cancelled));
                Assert.That(reads, Is.Zero);
                Assert.That(loggedSecrets, Is.Zero);
            }
            finally { Application.logMessageReceived -= capture; }
        }

        [Test]
        public void N05_LateDefaultCannotOpenAfterSourceReturnsThroughHistory()
        {
            var decision = new UniTaskCompletionSource<LinkOutcome>();
            manager.NavigationHandler = new Handler((_, _) => decision.Task);
            LinkOutcome? outcome = null;
            manager.NavigationCompleted += (_, result) => outcome = result;
            var container = Open();
            var first = container.GetCurrent();
            first.GetEntityByID("door").OnClickHandler();
            manager.OpenMarkupAsync("", BaseUri, first, OpenMode.self).GetAwaiter().GetResult();
            container.prev();
            Assert.That(container.GetCurrent(), Is.SameAs(first));

            decision.TrySetResult(LinkOutcome.UseDefault);

            Assert.That(outcome, Is.EqualTo(LinkOutcome.Cancelled));
            Assert.That(container.GetCurrent(), Is.SameAs(first));
            Assert.That(reads, Is.Zero);
        }

        private Container Open(string markup = Markup) => manager.OpenMarkupAsync(markup, BaseUri).GetAwaiter().GetResult();

        private sealed class Handler : IHomlNavigationHandler
        {
            private readonly Func<HomlLinkRequest, CancellationToken, UniTask<LinkOutcome>> navigate;
            internal Handler(Func<HomlLinkRequest, CancellationToken, UniTask<LinkOutcome>> navigate) =>
                this.navigate = navigate;
            public UniTask<LinkOutcome> NavigateAsync(HomlLinkRequest request, CancellationToken sourceLifetime) =>
                navigate(request, sourceLifetime);
        }

        private sealed class ClickRuntime : IHomlJavaScriptRuntime, IHomlJavaScriptClickRuntime
        {
            internal Func<bool> Deliver { get; private set; }
            public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition) { }
            public void Tick() { }
            public void Dispose() { }
            public bool TryQueueClick(string id, Func<bool> canDeliver)
            {
                Deliver = canDeliver;
                return true;
            }
        }
    }
}
