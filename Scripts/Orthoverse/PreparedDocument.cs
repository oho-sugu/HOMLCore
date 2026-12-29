using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Orthoverse.DOM;
using UnityEngine;

namespace Orthoverse
{
    /// <summary>Owns a prepared, inactive HOML document until commit transfers it to a container.</summary>
    /// <remarks>Commit and Dispose must run on Unity's main thread.</remarks>
    public sealed class PreparedDocument : IDisposable
    {
        private enum State { Pending, Committing, Committed, Cancelled, Disposed }

        private readonly DocumentManager manager;
        private readonly CancellationTokenSource lifetime;
        private readonly CancellationTokenRegistration cancellation;
        private State state;

        internal PreparedDocument(DocumentManager manager, Document source, Container target,
            long generation, Vector3 origin, object parameter, CancellationToken caller)
        {
            this.manager = manager;
            Source = source;
            Target = target;
            Generation = generation;
            Origin = origin;
            Parameter = parameter;
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(caller, manager.destroyCancellationToken,
                source != null ? source.SelectionLifetime : default,
                target != null ? target.destroyCancellationToken : default);
            Token = lifetime.Token;
            cancellation = Token.Register(() => UniTask.Post(Cancel));
        }

        public Document Document { get; private set; }
        internal Document Source { get; }
        internal Container Target { get; }
        internal long Generation { get; }
        internal Vector3 Origin { get; }
        internal object Parameter { get; }
        internal CancellationToken Token { get; }
        internal bool IsCommitted => state == State.Committed;

        internal void Attach(Document document)
        {
            if (state != State.Pending)
            {
                document.Dispose();
                throw new OperationCanceledException(Token);
            }
            Document = document;
        }

        public Container Commit()
        {
            EnsureMainThread();
            if (state == State.Cancelled)
            {
                state = State.Disposed;
                throw new OperationCanceledException(Token);
            }
            if (state != State.Pending)
                throw new InvalidOperationException("This prepared document cannot be committed.");
            if (Document == null)
            {
                Release(State.Disposed);
                throw new InvalidOperationException("The prepared HOML document was destroyed.");
            }

            state = State.Committing;
            try
            {
                return manager.CommitPrepared(this);
            }
            catch
            {
                if (state != State.Committed)
                    Release(State.Disposed);
                throw;
            }
        }

        internal void MarkCommitted() => Release(State.Committed);

        internal void Cancel()
        {
            if (state != State.Pending)
                return;

            state = State.Cancelled;
            try { lifetime.Cancel(); }
            catch (AggregateException) { Debug.LogWarning("A HOML preparation cancellation callback failed."); }
            finally
            {
                Release(state);
            }
        }

        public void Dispose()
        {
            EnsureMainThread();
            if (state == State.Pending)
                Release(State.Disposed);
            else if (state == State.Cancelled)
                state = State.Disposed;
        }

        private static void EnsureMainThread()
        {
            if (!PlayerLoopHelper.IsMainThread)
                throw new InvalidOperationException("Prepared HOML documents must be used on the Unity main thread.");
        }

        private void Release(State finalState)
        {
            state = finalState;
            cancellation.Dispose();
            lifetime.Dispose();
            manager.Untrack(this);
            if (finalState == State.Committed)
                return;

            var document = Document;
            Document = null;
            if (document != null)
                document.Dispose();
        }
    }
}
