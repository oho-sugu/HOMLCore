using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;

namespace Orthoverse.DOM
{
    internal sealed class DocumentUpdateScheduler : IPlayerLoopItem
    {
        private static DocumentUpdateScheduler current;
        private static readonly ProfilerMarker UpdateMarker = new ProfilerMarker("HOML.DocumentScheduler.Update");

        private readonly HashSet<Document> documents = new HashSet<Document>();
        private readonly List<Document> snapshot = new List<Document>();
        private bool membershipChanged;

        internal static void Register(Document document)
        {
            if (current == null)
            {
                var scheduler = new DocumentUpdateScheduler();
                PlayerLoopHelper.AddAction(PlayerLoopTiming.LastUpdate, scheduler);
                current = scheduler;
            }
            if (current.documents.Add(document))
                current.membershipChanged = true;
        }

        internal static void Unregister(Document document)
        {
            if (current != null && current.documents.Remove(document))
                current.membershipChanged = true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => current = null;

        public bool MoveNext()
        {
            if (current != this)
                return false;

            using var sample = UpdateMarker.Auto();
            var now = Time.unscaledTimeAsDouble;
            if (membershipChanged)
            {
                snapshot.Clear();
                snapshot.AddRange(documents);
                membershipChanged = false;
            }

            foreach (var document in snapshot)
            {
                if (document == null)
                {
                    Unregister(document);
                    continue;
                }

                if (membershipChanged && !documents.Contains(document))
                    continue;

                try
                {
                    document.TickScheduledWork(now);
                }
                catch (Exception error)
                {
                    Debug.LogException(error, document);
                }
            }

            if (documents.Count != 0)
                return true;

            current = null;
            return false;
        }
    }
}
