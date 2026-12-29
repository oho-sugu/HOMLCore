using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using Orthoverse.DOM;
using Orthoverse.DOM.Entity;
using Orthoverse.Interaction;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Orthoverse.Tests
{
    public sealed class DocumentTests
    {
        [Test]
        public void WorkerRuntimeAppliesBatchesAndSendsStructuredCommands()
        {
            var transport = new WorkerTransport();
            using var runtime = new HomlJavaScriptWorkerRuntime(transport);
            var position = 0f;
            runtime.Start(new[] { "function start() {}" }, (_, x, _, _) =>
            {
                position = x;
                return true;
            }, (_, _, _) => UniTask.FromResult("ready"));
            runtime.Tick();
            runtime.Tick();
            Assert.That(transport.Commands, Is.EqualTo(new[] { "start" }));

            transport.StartReply.TrySetResult(@"{
                ""requests"":[{""id"":""cube"",""operation"":""position"",""x"":2,""y"":0,""z"":0}],
                ""apiRequest"":{""id"":1,""name"":""read"",""payload"":""""}
            }");
            Assert.That(position, Is.Zero);
            Assert.That(runtime.TryQueueClick("cube", () => true), Is.True);
            runtime.Tick();
            Assert.That(position, Is.EqualTo(2f));
            Assert.That(transport.ApiReply, Does.Contain("\"value\":\"ready\""));
            runtime.Tick();
            Assert.That(transport.Commands, Is.EqualTo(new[] { "start", "complete", "update" }));
            Assert.That(transport.Click, Is.EqualTo("cube"));
        }

        private sealed class WorkerTransport : IHomlJavaScriptWorkerTransport
        {
            internal readonly UniTaskCompletionSource<string> StartReply = new UniTaskCompletionSource<string>();
            internal readonly List<string> Commands = new List<string>();
            internal string ApiReply;
            internal string Click;

            public UniTask Initialize(string bootstrap, IReadOnlyList<string> scripts, CancellationToken token)
            {
                Assert.That(bootstrap, Does.Contain("__homlDrain"));
                Assert.That(scripts, Is.EqualTo(new[] { "function start() {}" }));
                return UniTask.CompletedTask;
            }

            public UniTask<string> Evaluate(string command, string clickTarget, string apiReplyJson, CancellationToken token)
            {
                Commands.Add(command);
                ApiReply = apiReplyJson;
                Click = clickTarget;
                return command == "start" ? StartReply.Task : UniTask.FromResult("");
            }

            public void Dispose() { }
        }

        [Test]
        public void LuaScriptTagsAreIgnored()
        {
            var document = Parser.getInstance().parse(new Uri("https://example.org/legacy.homl"),
                "<script type='text/lua'>function start() end</script><a-entity id='content'></a-entity>")
                .GetAwaiter().GetResult();
            try
            {
                Assert.That(document.HasJavaScript, Is.False);
                Assert.That(document.GetEntityByID("content"), Is.Not.Null);
            }
            finally
            {
                document.Dispose();
            }
        }

        [Test]
        public void HostClicksQueueOnceForKnownEntitiesAndRespectPause()
        {
            var document = Parser.getInstance().parse(new Uri("https://example.org/click.homl"),
                @"<a-entity id=""panel"" visible=""false""><a-entity id=""button""></a-entity></a-entity><script></script>")
                .GetAwaiter().GetResult();
            try
            {
                var runtime = new SceneRuntime();
                document.AttachJavaScriptRuntime(runtime);
                document.gameObject.SetActive(true);
                typeof(Document).GetMethod("TickScheduledWork", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(document, new object[] { 0d });
                var panel = document.GetEntityByID("panel").gameObject;
                Assert.That(panel.activeSelf, Is.False);
                Assert.That(document.TryQueueJavaScriptClick("button"), Is.False);
                panel.SetActive(true);
                Assert.That(document.TryQueueJavaScriptClick("unknown"), Is.False);
                Assert.That(document.TryQueueJavaScriptClick("button"), Is.True);
                Assert.That(document.TryQueueJavaScriptClick("button"), Is.False);
                Assert.That(runtime.TakeUpdate(), Does.Contain("onClick(({\"id\":\"button\"}).id)"));
                Assert.That(runtime.TakeUpdate(), Does.Not.Contain("onClick"));
                var beam = document.gameObject.AddComponent<BeamInteraction>();
                var button = document.GetEntityByID("button");
                var nativeClicks = 0;
                button.event_click += () => nativeClicks++;
                beam.SetPointerTarget(1, button, select: true);
                Assert.That(runtime.TakeUpdate(), Does.Not.Contain("onClick"));
                beam.AuthorizeJavaScriptClick = entity => entity == button;
                beam.SetPointerTarget(1, button, select: true);
                Assert.That(runtime.TakeUpdate(), Does.Contain("onClick"));
                beam.SetPointerTarget(1, button, select: true);
                beam.AuthorizeJavaScriptClick = null;
                Assert.That(runtime.TakeUpdate(), Does.Not.Contain("onClick"));
                beam.AuthorizeJavaScriptClick = _ => true;
                beam.SetPointerTarget(1, button, select: true);
                beam.AuthorizeJavaScriptClick = _ => throw new InvalidOperationException("Click policy failed.");
                LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("Click policy failed"));
                Assert.That(runtime.TakeUpdate(), Does.Contain("typeof update").And.Not.Contain("onClick"));
                beam.AuthorizeJavaScriptClick = _ => true;
                beam.SetPointerTarget(1, button, select: true);
                Assert.That(runtime.TakeUpdate(), Does.Contain("onClick"));
                Assert.That(nativeClicks, Is.EqualTo(5));
                panel.SetActive(false);
                Assert.That(document.TryQueueJavaScriptClick("button"), Is.False);
                panel.SetActive(true);
                Assert.That(document.TryQueueJavaScriptClick("button"), Is.True);
                panel.SetActive(false);
                Assert.That(runtime.TakeUpdate(), Does.Not.Contain("onClick"));
                panel.SetActive(true);
                document.SetScriptSchedule(true);
                Assert.That(document.TryQueueJavaScriptClick("button"), Is.False);
            }
            finally
            {
                document.Dispose();
            }
        }

        [Test]
        public void SchedulerBudgets128SimultaneousDocuments()
        {
            const int count = 128;
            const int limit = 16;
            var documents = new List<Document>(count);
            var runtimes = new List<ApiOnlyRuntime>(count);
            var previousLimit = DocumentManager.MaxScriptDocumentsPerFrame;
            var previousTimeBudget = DocumentManager.ScriptTimeBudgetPerFrame;
            var schedulerType = typeof(Document).Assembly.GetType("Orthoverse.DOM.DocumentUpdateScheduler");
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var register = schedulerType.GetMethod("Register", flags);
            try
            {
                DocumentManager.MaxScriptDocumentsPerFrame = limit;
                DocumentManager.ScriptTimeBudgetPerFrame = null;
                var address = new Uri("https://example.org/budget.homl");
                for (int i = 0; i < count; i++)
                {
                    var document = Parser.getInstance().parse(address, "<script></script>")
                        .GetAwaiter().GetResult();
                    documents.Add(document);
                    var runtime = new ApiOnlyRuntime();
                    runtimes.Add(runtime);
                    document.AttachJavaScriptRuntime(runtime);
                    document.gameObject.SetActive(true);
                    register.Invoke(null, new object[] { document });
                }

                var scheduler = schedulerType.GetField("current", flags).GetValue(null);
                var step = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), scheduler,
                    schedulerType.GetMethod("MoveNext"));
                for (int i = 0; i < count / limit; i++)
                    step();
                Assert.That(runtimes.TrueForAll(runtime => runtime.Ticks == 1), Is.True);

                const int frames = 128;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < frames; i++)
                    step();
                watch.Stop();
                Assert.That(runtimes.TrueForAll(runtime => runtime.Ticks == 1 + frames * limit / count), Is.True);
                Debug.Log($"HOML scheduler: {count} documents, {limit} updates/frame, {frames} steps in {watch.Elapsed.TotalMilliseconds:F2} ms.");
            }
            finally
            {
                foreach (var document in documents)
                    document.Dispose();
                DocumentManager.MaxScriptDocumentsPerFrame = previousLimit;
                DocumentManager.ScriptTimeBudgetPerFrame = previousTimeBudget;
            }
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public void ScriptBudgetRotatesAcrossDueDocuments(bool useTimeBudget, bool removeFirst)
        {
            var documents = new List<Document>();
            var runtimes = new List<SceneRuntime>();
            var previousBudget = DocumentManager.MaxScriptDocumentsPerFrame;
            var previousTimeBudget = DocumentManager.ScriptTimeBudgetPerFrame;
            try
            {
                DocumentManager.MaxScriptDocumentsPerFrame = useTimeBudget ? int.MaxValue : 1;
                DocumentManager.ScriptTimeBudgetPerFrame = useTimeBudget ? TimeSpan.FromMilliseconds(1) : null;
                for (int i = 0; i < 3; i++)
                {
                    var document = Parser.getInstance().parse(new Uri("https://example.org/budget.homl"),
                        "<script>function start() {}</script>").GetAwaiter().GetResult();
                    documents.Add(document);
                    var runtime = new SceneRuntime();
                    if (useTimeBudget)
                        runtime.OnTick = () => Thread.Sleep(5);
                    runtimes.Add(runtime);
                    document.AttachJavaScriptRuntime(runtime);
                    document.gameObject.SetActive(true);
                }

                var schedulerType = typeof(Document).Assembly.GetType("Orthoverse.DOM.DocumentUpdateScheduler");
                const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
                var register = schedulerType.GetMethod("Register", flags);
                foreach (var document in documents)
                    register.Invoke(null, new object[] { document });
                var scheduler = schedulerType.GetField("current", flags).GetValue(null);
                var advance = schedulerType.GetMethod("MoveNext");
                var activeBudget = DocumentManager.MaxScriptDocumentsPerFrame;
                DocumentManager.MaxScriptDocumentsPerFrame = 0;
                advance.Invoke(scheduler, null);
                Assert.That(runtimes.TrueForAll(runtime => runtime.Ticks == 0), Is.True);
                Assert.That(documents.TrueForAll(document => document.IsScriptUpdateSuspended), Is.True);
                const BindingFlags documentFlags = BindingFlags.Instance | BindingFlags.NonPublic;
                var dirty = typeof(Document).GetField("boundsNeedRefresh", documentFlags);
                documents[0].InvalidateBounds();
                Assert.That(dirty.GetValue(documents[0]), Is.True);
                advance.Invoke(scheduler, null);
                Assert.That(dirty.GetValue(documents[0]), Is.False);
                Assert.That(runtimes.TrueForAll(runtime => runtime.Ticks == 0), Is.True);
                Assert.That(schedulerType.GetField("membershipChanged", documentFlags).GetValue(scheduler), Is.True);
                DocumentManager.MaxScriptDocumentsPerFrame = activeBudget;
                Assert.That(documents.TrueForAll(document => !document.IsScriptUpdateSuspended), Is.True);
                advance.Invoke(scheduler, null);
                Assert.That(runtimes[0].Ticks + runtimes[1].Ticks + runtimes[2].Ticks, Is.EqualTo(1));
                SceneRuntime expectedNext = null;
                if (removeFirst)
                {
                    var snapshot = (List<Document>)schedulerType.GetField("snapshot",
                        BindingFlags.Instance | BindingFlags.NonPublic).GetValue(scheduler);
                    expectedNext = runtimes[documents.IndexOf(snapshot[1])];
                    snapshot[0].Dispose();
                }
                for (int i = 2; i <= 3; i++)
                {
                    advance.Invoke(scheduler, null);
                    Assert.That(runtimes[0].Ticks + runtimes[1].Ticks + runtimes[2].Ticks, Is.EqualTo(i));
                    if (i == 2 && expectedNext != null)
                        Assert.That(expectedNext.Ticks, Is.EqualTo(1));
                }
                Assert.That(runtimes.TrueForAll(runtime => runtime.Ticks == 1), Is.True);
            }
            finally
            {
                foreach (var document in documents)
                    if (document != null)
                        document.Dispose();
                DocumentManager.MaxScriptDocumentsPerFrame = previousBudget;
                DocumentManager.ScriptTimeBudgetPerFrame = previousTimeBudget;
            }
        }

        [UnityTest]
        public IEnumerator JavaScriptApiTimeoutRejectsNonCooperativeOperation()
        {
            var document = Parser.getInstance().parse(new Uri("https://example.org/api.homl"),
                "<script>function start() {}</script>").GetAwaiter().GetResult();
            try
            {
                var runtime = new SceneRuntime();
                var pending = new UniTaskCompletionSource<string>();
                CancellationToken operationToken = default;
                var operations = new Dictionary<string, HomlApiOperation>
                {
                    ["read"] = (_, token) =>
                    {
                        operationToken = token;
                        return pending.Task;
                    }
                };
                document.AttachJavaScriptRuntime(runtime, operations: operations,
                    apiTimeout: TimeSpan.FromMilliseconds(30));
                document.gameObject.SetActive(true);
                typeof(Document).GetMethod("TickScheduledWork", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(document, new object[] { 0d });
                runtime.Receive(@"{""requests"":[],""apiRequest"":{""id"":1,""name"":""read"",""payload"":""""}}");
                var deadline = Time.realtimeSinceStartupAsDouble + 3;
                while (runtime.Completion == null && Time.realtimeSinceStartupAsDouble < deadline)
                {
                    yield return null;
                    runtime.Tick();
                }
                Assert.That(operationToken.IsCancellationRequested, Is.True);
                Assert.That(runtime.Completion, Does.Contain("\"ok\":false"));
                pending.TrySetResult("late");
                runtime.Tick();
                Assert.That(runtime.Completion, Is.Null);
            }
            finally
            {
                document.Dispose();
            }
        }

        [Test]
        public void JavaScriptPositionOnlyInvalidatesBoundsForAnActualChange()
        {
            const string source = @"<a-box id=""box""></a-box><script>function start() {}</script>";
            var document = Parser.getInstance().parse(new Uri("https://example.org/position.homl"), source)
                .GetAwaiter().GetResult();
            try
            {
                var runtime = new SceneRuntime();
                var failPolicy = true;
                document.AttachJavaScriptRuntime(runtime, authorizePosition: id => failPolicy
                    ? throw new InvalidOperationException("Position policy failed.")
                    : id == "box");
                document.gameObject.SetActive(true);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var tick = typeof(Document).GetMethod("TickScheduledWork", flags);
                var dirty = typeof(Document).GetField("boundsNeedRefresh", flags);
                tick.Invoke(document, new object[] { 0d });

                LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("Position policy failed"));
                Assert.That(runtime.SetPosition("box", 1, 0, 0), Is.False);
                Assert.That(document.GetEntityByID("box").transform.localPosition.x, Is.Zero);
                failPolicy = false;
                Assert.That(runtime.SetPosition("box", 0, 0, 0), Is.True);
                Assert.That(dirty.GetValue(document), Is.False);
                Assert.That(runtime.SetPosition("box", 0.000001f, 0, 0), Is.True);
                Assert.That(document.GetEntityByID("box").transform.localPosition.x, Is.EqualTo(0.000001f));
                Assert.That(dirty.GetValue(document), Is.True);
            }
            finally
            {
                document.Dispose();
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void JavaScriptVisibilityRequiresAnExplicitPolicy(bool authorize)
        {
            const string source = @"<a-entity id=""allowed""><a-entity id=""child""></a-entity></a-entity>
                <a-entity id=""denied""></a-entity><script>function start() {}</script>";
            var document = Parser.getInstance().parse(new Uri("https://example.org/visibility.homl"), source)
                .GetAwaiter().GetResult();
            try
            {
                var runtime = new SceneRuntime();
                Func<string, bool> policy = authorize ? id => id == "allowed" : null;
                document.AttachJavaScriptRuntime(runtime, authorizeVisibility: policy);
                document.gameObject.SetActive(true);
                var tick = typeof(Document).GetMethod("TickScheduledWork", BindingFlags.Instance | BindingFlags.NonPublic);
                tick.Invoke(document, new object[] { 0d });

                var child = document.GetEntityByID("child").gameObject;
                Assert.That(runtime.SetVisible("allowed", false), Is.EqualTo(authorize));
                Assert.That(child.activeInHierarchy, Is.EqualTo(!authorize));
                Assert.That(runtime.SetVisible("denied", false), Is.False);
                Assert.That(document.GetEntityByID("denied").gameObject.activeInHierarchy, Is.True);
                Assert.That(runtime.SetVisible("allowed", true), Is.EqualTo(authorize));
                Assert.That(child.activeInHierarchy, Is.True);

                document.SetScriptSchedule(true);
                Assert.That(runtime.SetVisible("allowed", false), Is.False);
                Assert.That(child.activeInHierarchy, Is.True);
            }
            finally
            {
                document.Dispose();
            }
        }

        [Test]
        public void DynamicApiPolicyRequiresARuntimeThatCanCheckDelivery()
        {
            var document = Parser.getInstance().parse(new Uri("https://example.org/api.homl"),
                "<script>function start() {}</script>").GetAwaiter().GetResult();
            try
            {
                var runtime = new ApiOnlyRuntime();
                var operations = new Dictionary<string, HomlApiOperation>
                {
                    ["read"] = (_, _) => UniTask.FromResult("result")
                };
                Assert.Throws<NotSupportedException>(() => document.AttachJavaScriptRuntime(runtime,
                    operations: operations, authorizeApiOperation: _ => true));
                Assert.That(runtime.Disposed, Is.False);
                document.AttachJavaScriptRuntime(runtime, operations: operations);
                document.Dispose();
                Assert.That(runtime.Disposed, Is.True);
            }
            finally
            {
                if (document != null)
                    document.Dispose();
            }
        }

        private sealed class ApiOnlyRuntime : IHomlJavaScriptApiRuntime
        {
            internal int Ticks { get; private set; }
            internal bool Disposed { get; private set; }
            public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition) { }
            public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition, HomlCallApi callApi) { }
            public void Tick() => Ticks++;
            public void Dispose() => Disposed = true;
        }

        [Test]
        public void JavaScriptApiAuthorizationIsReevaluatedForEachCall()
        {
            var document = Parser.getInstance().parse(new Uri("https://example.org/api.homl"),
                "<script>function start() {}</script>").GetAwaiter().GetResult();
            try
            {
                var runtime = new SceneRuntime();
                var allowed = true;
                var calls = 0;
                var pending = new UniTaskCompletionSource<string>();
                var operations = new Dictionary<string, HomlApiOperation>
                {
                    ["read"] = (_, _) => ++calls == 1 ? UniTask.FromResult("first") : pending.Task
                };
                document.AttachJavaScriptRuntime(runtime, operations: operations,
                    authorizeApiOperation: name => allowed && name == "read");
                document.gameObject.SetActive(true);
                typeof(Document).GetMethod("TickScheduledWork", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(document, new object[] { 0d });

                const string batch = @"{""requests"":[],""apiRequest"":{""id"":1,""name"":""read"",""payload"":""""}}";
                runtime.Receive(batch);
                runtime.Tick();
                Assert.That(runtime.Completion, Does.Contain("\"ok\":true"));
                allowed = false;
                runtime.Receive(batch);
                runtime.Tick();
                Assert.That(runtime.Completion, Does.Contain("\"ok\":false"));
                Assert.That(calls, Is.EqualTo(1));

                allowed = true;
                runtime.Receive(batch);
                allowed = false;
                pending.TrySetResult("private result");
                runtime.Tick();
                Assert.That(runtime.Completion, Does.Contain("\"ok\":false"));
                Assert.That(runtime.Completion, Does.Not.Contain("private result"));
                Assert.That(calls, Is.EqualTo(2));

                pending = new UniTaskCompletionSource<string>();
                allowed = true;
                runtime.Receive(batch);
                document.SetScriptSchedule(true);
                pending.TrySetResult("held result");
                allowed = false;
                document.SetScriptSchedule(false);
                runtime.Tick();
                Assert.That(runtime.Completion, Does.Contain("\"ok\":false"));
                Assert.That(runtime.Completion, Does.Not.Contain("held result"));
                Assert.That(calls, Is.EqualTo(3));
            }
            finally
            {
                document.Dispose();
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void JavaScriptApiResponseRespectsDocumentLifetime(bool disposeWhilePending)
        {
            const string source = "<script>function start() {}</script>";
            var document = Parser.getInstance().parse(new Uri("https://example.org/api.homl"), source)
                .GetAwaiter().GetResult();
            try
            {
                var runtime = new SceneRuntime();
                var pending = new UniTaskCompletionSource<string>();
                CancellationToken operationToken = default;
                var operations = new Dictionary<string, HomlApiOperation>
                {
                    ["read"] = (payload, token) =>
                    {
                        operationToken = token;
                        return pending.Task;
                    }
                };
                document.AttachJavaScriptRuntime(runtime, operations: operations);
                document.gameObject.SetActive(true);
                var tick = typeof(Document).GetMethod("TickScheduledWork", BindingFlags.Instance | BindingFlags.NonPublic);
                tick.Invoke(document, new object[] { 0d });
                runtime.Receive(@"{""requests"":[],""apiRequest"":{""id"":1,""name"":""read"",""payload"":""""}}");
                Assert.That(operationToken.CanBeCanceled, Is.True);
                Assert.That(runtime.Completion, Is.Null);

                document.SetScriptSchedule(true);
                if (disposeWhilePending)
                {
                    document.Dispose();
                    Assert.That(operationToken.IsCancellationRequested, Is.True);
                    pending.TrySetResult("late");
                    runtime.Tick();
                    Assert.That(runtime.Completion, Is.Null);
                    return;
                }

                pending.TrySetResult("ready");
                tick.Invoke(document, new object[] { 1d });
                Assert.That(operationToken.IsCancellationRequested, Is.False);
                Assert.That(runtime.Completion, Is.Null);
                document.SetScriptSchedule(false);
                tick.Invoke(document, new object[] { 2d });
                Assert.That(runtime.Completion, Does.Contain("\"ready\""));
                tick.Invoke(document, new object[] { 3d });
                Assert.That(runtime.Completion, Is.Null);
            }
            finally
            {
                if (document != null)
                    document.Dispose();
            }
        }

        private sealed class SceneRuntime : IHomlJavaScriptSceneRuntime, IHomlJavaScriptClickRuntime
        {
            private const BindingFlags BridgeMethods = BindingFlags.Instance | BindingFlags.NonPublic;
            private static readonly Type BridgeType = typeof(Document).Assembly.GetType("Orthoverse.DOM.HomlJavaScriptMessages");
            private IDisposable bridge;
            internal HomlSetPosition SetPosition { get; private set; }
            internal HomlSetVisible SetVisible { get; private set; }
            internal string Completion { get; private set; }
            internal int Ticks { get; private set; }
            internal Action OnTick { get; set; }

            public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition) =>
                throw new NotSupportedException();

            public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition, HomlCallApi callApi) =>
                throw new NotSupportedException();

            public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition,
                HomlCallApi callApi, HomlSetVisible setVisible, Func<string, bool> authorizeApiDelivery = null)
            {
                SetPosition = setPosition;
                SetVisible = setVisible;
                bridge = (IDisposable)Activator.CreateInstance(BridgeType, BridgeMethods, null,
                    new object[] { setPosition, callApi, setVisible, authorizeApiDelivery }, null);
            }

            internal void Receive(string payload) =>
                BridgeType.GetMethod("ApplyReply", BridgeMethods).Invoke(bridge, new object[] { payload });

            public bool TryQueueClick(string entityId, Func<bool> canDeliver) =>
                (bool)BridgeType.GetMethod("TryQueueClick", BridgeMethods).Invoke(bridge, new object[] { entityId, canDeliver });

            internal string TakeUpdate() =>
                (string)BridgeType.GetMethod("TakeUpdate", BridgeMethods).Invoke(bridge, null);

            public void Tick()
            {
                Ticks++;
                OnTick?.Invoke();
                Completion = (string)BridgeType.GetMethod("TakeCompletion", BridgeMethods).Invoke(bridge, null);
            }

            public void Dispose() => bridge?.Dispose();
        }

        [Test]
        public void TextPrimitiveMapsLabelAttributesWithoutReplacingEntityTransform()
        {
            const string source = @"<a-text id=""label"" value=""A &amp; B"" color=""#0F0""
                width=""4"" height=""2"" align=""center"" baseline=""bottom"" wrap-count=""20""
                position=""1 2 3""></a-text>";
            var document = Parser.getInstance().parse(new Uri("https://example.org/text.homl"), source)
                .GetAwaiter().GetResult();
            try
            {
                var entity = document.GetEntityByID("label");
                Assert.That(entity, Is.TypeOf<AText>());
                Assert.That(entity.transform.localPosition, Is.EqualTo(new Vector3(1, 2, 3)));
                var label = entity.GetComponentInChildren<TextMeshPro>(true);
                Assert.That(label.text, Is.EqualTo("A & B"));
                Assert.That(label.color, Is.EqualTo(Color.green));
                Assert.That(label.rectTransform.sizeDelta, Is.EqualTo(new Vector2(4, 2)));
                Assert.That(label.alignment, Is.EqualTo(TextAlignmentOptions.Bottom));
            }
            finally
            {
                document.Dispose();
            }
        }

        [Test]
        public void DecimalTransformsAndDimensionsAreIndependentOfDeviceCulture()
        {
            var previous = CultureInfo.CurrentCulture;
            Document document = null;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                const string source = @"<a-box id=""box"" shader=""standard"" width=""1.5""
                    position=""2.5   -1.25  5e-1""></a-box>";
                document = Parser.getInstance().parse(new Uri("https://example.org/decimal.homl"), source)
                    .GetAwaiter().GetResult();
                var entity = document.GetEntityByID("box");
                Assert.That(entity.transform.localPosition, Is.EqualTo(new Vector3(2.5f, -1.25f, 0.5f)));
                Assert.That(entity.GetComponent<MeshFilter>().sharedMesh.bounds.size.x, Is.EqualTo(1.5f));
                Assert.Throws<FormatException>(() => ParseUtil.parseVec3("NaN 0 0"));
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
                if (document != null)
                    document.Dispose();
            }
        }

        [Test]
        public void ParserCreatesInactiveDocumentWithExplicitBoundsAndScripts()
        {
            const string source = @"<html><head><title>Test world</title></head>
                <body bounds=""center: 1 2 3; size: 4 5 6"">
                    <a-scene id=""world""></a-scene><script>function start() {}</script>
                </body></html>";
            var document = Parser.getInstance().parse(new Uri("https://example.org/world.homl"), source)
                .GetAwaiter().GetResult();
            try
            {
                Assert.That(document.title, Is.EqualTo("Test world"));
                Assert.That(document.GetEntityByID("world"), Is.TypeOf<AScene>());
                Assert.That(document.HasJavaScript, Is.True);
                Assert.That(document.gameObject.activeSelf, Is.False);

                var collider = document.GetComponent<BoxCollider>();
                Assert.That(collider.enabled, Is.True);
                Assert.That(collider.center, Is.EqualTo(new Vector3(1, 2, 3)));
                Assert.That(collider.size, Is.EqualTo(new Vector3(4, 5, 6)));
            }
            finally
            {
                Object.DestroyImmediate(document.gameObject);
            }
        }

        [Test]
        public void ColliderUsesDocumentSpaceUnderTransformedParent()
        {
            var parent = new GameObject("Parent");
            try
            {
                parent.SetActive(false);
                parent.transform.SetPositionAndRotation(new Vector3(10, -2, 6), Quaternion.Euler(20, 60, 30));
                parent.transform.localScale = new Vector3(5, 1, 2);
                var document = new GameObject("Document").AddComponent<Document>();
                document.transform.SetParent(parent.transform, false);
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.transform.SetParent(document.transform, false);
                cube.transform.localPosition = new Vector3(2, 0, 0);
                cube.transform.localRotation = Quaternion.Euler(0, 0, 90);
                cube.transform.localScale = new Vector3(-2, 1, 3);

                document.init(Array.Empty<EntityBase>(), "");
                var bounds = document.GetComponent<BoxCollider>();
                Assert.That(bounds.enabled, Is.True);
                Assert.That(bounds.center.x, Is.EqualTo(2).Within(0.001));
                Assert.That(bounds.center.y, Is.EqualTo(0).Within(0.001));
                Assert.That(bounds.center.z, Is.EqualTo(0).Within(0.001));
                Assert.That(bounds.size.x, Is.EqualTo(1).Within(0.001));
                Assert.That(bounds.size.y, Is.EqualTo(2).Within(0.001));
                Assert.That(bounds.size.z, Is.EqualTo(3).Within(0.001));

                var tick = typeof(Document).GetMethod("TickScheduledWork", BindingFlags.Instance | BindingFlags.NonPublic);
                cube.transform.localPosition = new Vector3(4, 0, 0);
                document.InvalidateBounds();
                cube.transform.localPosition = new Vector3(5, 0, 0);
                document.InvalidateBounds();
                Assert.That(bounds.center.x, Is.EqualTo(2).Within(0.001));
                tick.Invoke(document, new object[] { 0d });
                Assert.That(bounds.center.x, Is.EqualTo(5).Within(0.001));

                cube.transform.localPosition = new Vector3(6, 0, 0);
                tick.Invoke(document, new object[] { 1d });
                Assert.That(bounds.center.x, Is.EqualTo(5).Within(0.001));
            }
            finally
            {
                Object.DestroyImmediate(parent);
            }
        }
    }
}
