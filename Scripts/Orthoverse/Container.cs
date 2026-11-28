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

        /// <summary>Maximum live documents in this container, including the current document.</summary>
        public int HistoryLimit
        {
            get => historyLimit;
            set
            {
                if (value < 1)
                    throw new ArgumentOutOfRangeException(nameof(value), "History must include the current document.");
                historyLimit = value;
                TrimHistory();
            }
        }

        private void RemoveDocument(LinkedListNode<Document> node)
        {
            documents.Remove(node);
            node.Value.Dispose();
        }

        private void TrimHistory()
        {
            while (documents.Count > historyLimit)
                RemoveDocument(documents.First == current ? documents.Last : documents.First);
        }

        public void Add(Document d)
        {
            if (current != null)
            {
                current.Value.SetActive(false);
                while (current.Next != null)
                    RemoveDocument(documents.Last);
            }

            current = documents.AddLast(d);
            TrimHistory();
            ActivateCurrent();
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
            if(hasNext()){
                current.Value.SetActive(false);
                current = current.Next;
                ActivateCurrent();
            }
        }
        public void prev(){
            if(hasPrev()){
                current.Value.SetActive(false);
                current = current.Previous;
                ActivateCurrent();
            }
        }

        private void ActivateCurrent()
        {
            RefreshCurrentProximity();
            current.Value.SetActive(true);
        }

        private void OnTransformParentChanged() => RefreshCurrentProximity();

        private void RefreshCurrentProximity()
        {
            var document = GetCurrent();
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

        public void Dispose(){
            foreach(Document d in documents){
                d.Dispose();
            }
            Destroy(gameObject);
        }
    }
}
