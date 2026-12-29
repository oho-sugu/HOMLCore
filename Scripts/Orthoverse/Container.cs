using System;
using System.Collections.Generic;
using UnityEngine;

using Orthoverse.DOM;

namespace Orthoverse
{
    public class Container : MonoBehaviour
    {
        private readonly LinkedList<Document> documents = new LinkedList<Document>();

        private LinkedListNode<Document> current;
        internal const int DefaultHistoryLimit = 10;
        private int historyLimit = DefaultHistoryLimit;
        private long generation;
        private bool switching;
        internal bool IsDisposed { get; private set; }
        internal Action<Document> AfterStagedActivation { get; set; }

        /// <summary>Maximum live documents in this container, including the current document.</summary>
        public int HistoryLimit
        {
            get => historyLimit;
            set
            {
                EnsureMutable();
                if (value < 1)
                    throw new ArgumentOutOfRangeException(nameof(value), "History must include the current document.");
                switching = true;
                try
                {
                    historyLimit = value;
                    TrimHistory();
                }
                finally
                {
                    switching = false;
                }
            }
        }

        private void RemoveDocument(LinkedListNode<Document> node)
        {
            documents.Remove(node);
            Cleanup(() => node.Value.Dispose());
        }

        private void TrimHistory()
        {
            while (documents.Count > historyLimit)
                RemoveDocument(documents.First == current ? documents.Last : documents.First);
        }

        internal long BeginReplacement(Document source)
        {
            EnsureMutable();
            if (GetCurrent() != source)
                throw new OperationCanceledException("The source document is no longer current.");
            return ++generation;
        }

        internal bool CanReplace(Document source, long expectedGeneration) =>
            !IsDisposed && generation == expectedGeneration && GetCurrent() == source;

        public void Add(Document d) => Add(d, null, null);

        internal void Add(Document document, Action validate, Action transferOwnership)
        {
            EnsureMutable();
            if (document == null || document.IsDisposed)
                throw new ArgumentException("A live document is required.", nameof(document));
            for (var node = documents.First; node != null; node = node.Next)
                if (node.Value == document)
                    throw new InvalidOperationException("This container already owns the document.");

            switching = true;
            var previous = current;
            try
            {
                var staged = previous == null ? documents.AddFirst(document) : documents.AddAfter(previous, document);
                try
                {
                    Activate(document);
                    AfterStagedActivation?.Invoke(document);
                    validate?.Invoke();
                    if (this == null || IsDisposed || document == null || document.IsDisposed ||
                        !document.gameObject.activeSelf)
                        throw new OperationCanceledException("The staged navigation is no longer active.");
                }
                catch
                {
                    if (staged.List != null)
                        documents.Remove(staged);
                    if (document != null && !document.IsDisposed)
                        Cleanup(() => document.SetActive(false));
                    throw;
                }

                current = staged;
                generation++;
                transferOwnership?.Invoke();
                if (previous != null)
                    Cleanup(() => previous.Value.SetActive(false));
                while (staged.Next != null)
                    RemoveDocument(staged.Next);
                TrimHistory();
            }
            finally
            {
                switching = false;
            }
        }

        private bool hasNext(){
            if(current != null){
                return (current.Next != null);
            }
            return false;
        }

        private bool hasPrev(){
            if(current != null){
                return (current.Previous != null);
            }
            return false;
        }
        public void next(){
            EnsureMutable();
            if (hasNext())
                MoveCurrent(current.Next);
        }
        public void prev(){
            EnsureMutable();
            if (hasPrev())
                MoveCurrent(current.Previous);
        }

        private void MoveCurrent(LinkedListNode<Document> next)
        {
            switching = true;
            try
            {
                current.Value.SetActive(false);
                current = next;
                generation++;
                Activate(next.Value);
            }
            finally
            {
                switching = false;
            }
        }

        private static void Cleanup(Action action)
        {
            try { action(); }
            catch (Exception) { Debug.LogWarning("A HOML history cleanup callback failed."); }
        }

        private void EnsureMutable()
        {
            if (IsDisposed || switching)
                throw new InvalidOperationException("The container is disposed or switching documents.");
        }

        private void Activate(Document document)
        {
            RefreshProximity(document);
            document.SetActive(true);
        }

        private void OnTransformParentChanged() => RefreshProximity(GetCurrent());

        private void RefreshProximity(Document document)
        {
            if (document == null)
                return;

            var parent = transform.parent;
            if (parent != null && parent.TryGetComponent<DocumentProximityController>(out var controller) &&
                controller.TryApplyPolicy(document))
                return;

            document.SetProximityScriptSchedule(false, 0);
        }

        public Document GetCurrent(){
            if(current != null) return current.Value;
            return null;
        }

        public void Dispose()
        {
            if (IsDisposed)
                return;
            EnsureMutable();
            IsDisposed = true;
            current = null;
            while (documents.First != null)
                RemoveDocument(documents.First);
            if (Application.isPlaying)
                Destroy(gameObject);
            else
                DestroyImmediate(gameObject);
        }

        private void OnDestroy()
        {
            IsDisposed = true;
            current = null;
            documents.Clear();
            AfterStagedActivation = null;
        }
    }
}
