using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Unity.Profiling;

namespace Orthoverse.DOM
{
    /// <summary>Host transport for one document worker. Implementations own evaluation deadlines and worker termination.</summary>
    /// <remarks>Methods run on the Unity main thread and should return promptly. Evaluate accepts
    /// start, update, or complete. It returns a HOML command batch or an empty string.</remarks>
    public interface IHomlJavaScriptWorkerTransport : IDisposable
    {
        UniTask Initialize(string bootstrap, IReadOnlyList<string> scripts, CancellationToken cancellationToken);
        UniTask<string> Evaluate(string command, string clickTarget, string apiReplyJson,
            CancellationToken cancellationToken);
    }

    /// <summary>Adapts a structured worker transport to the HOML document scheduler.</summary>
    /// <remarks>The host is responsible for providing a transport with the isolation its content requires.</remarks>
    public sealed class HomlJavaScriptWorkerRuntime : IHomlJavaScriptSceneRuntime, IHomlJavaScriptClickRuntime
    {
        private static readonly ProfilerMarker DispatchMarker = new ProfilerMarker("HOML.JavaScript.Worker.Dispatch");
        private readonly IHomlJavaScriptWorkerTransport transport;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private HomlJavaScriptMessages messages;
        private Exception fault;
        private string batch;
        private bool pending;
        private bool started;
        private bool disposed;

        public HomlJavaScriptWorkerRuntime(IHomlJavaScriptWorkerTransport transport)
        {
            this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition) =>
            Start(scripts, setPosition, null);

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition, HomlCallApi callApi) =>
            Start(scripts, setPosition, callApi, null);

        public void Start(IReadOnlyList<string> scripts, HomlSetPosition setPosition,
            HomlCallApi callApi, HomlSetVisible setVisible, Func<string, bool> authorizeApiDelivery = null)
        {
            if (disposed || messages != null)
                throw new InvalidOperationException("The document worker cannot be started.");

            messages = new HomlJavaScriptMessages(setPosition, callApi, setVisible, authorizeApiDelivery);
            var token = lifetime.Token;
            Receive(Initialize(scripts, token), token).Forget();
        }

        private async UniTask<string> Initialize(IReadOnlyList<string> scripts, CancellationToken token)
        {
            await transport.Initialize(HomlJavaScriptMessages.Bootstrap, scripts, token);
            return null;
        }

        public bool TryQueueClick(string entityId, Func<bool> canDeliver) =>
            messages?.TryQueueClick(entityId, canDeliver) == true;

        public void Tick()
        {
            if (disposed || pending || messages == null)
                return;
            if (fault != null)
                throw new InvalidOperationException("Document worker evaluation failed.", fault);

            var reply = batch;
            batch = null;
            messages.ApplyReply(reply);
            if (disposed)
                return;

            var completion = messages.TakeCompletionJson();
            if (disposed)
                return;
            var command = completion != null ? "complete" : started ? "update" : "start";
            var click = command == "update" ? messages.TakeClickTarget() : null;
            if (disposed)
                return;
            started = true;
            var token = lifetime.Token;
            using var sample = DispatchMarker.Auto();
            Receive(transport.Evaluate(command, click, completion, token), token).Forget();
        }

        private async UniTask Receive(UniTask<string> operation, CancellationToken token)
        {
            pending = true;
            try
            {
                var result = await operation.AttachExternalCancellation(token);
                await UniTask.SwitchToMainThread();
                if (!disposed)
                    batch = result;
            }
            catch (Exception error)
            {
                await UniTask.SwitchToMainThread();
                if (!disposed)
                    fault = error;
            }
            finally
            {
                pending = false;
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            batch = null;
            try
            {
                lifetime.Cancel();
            }
            finally
            {
                lifetime.Dispose();
                try
                {
                    messages?.Dispose();
                }
                finally
                {
                    messages = null;
                    transport.Dispose();
                }
            }
        }
    }
}
