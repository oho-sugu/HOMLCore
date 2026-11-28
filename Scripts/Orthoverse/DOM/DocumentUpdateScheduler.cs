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
        private int nextIndex;
        internal static int ScriptBudget { get; set; } = int.MaxValue;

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
        private static void Reset()
        {
            current = null;
            ScriptBudget = int.MaxValue;
        }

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

            int remaining = ScriptBudget;
            int index = nextIndex < snapshot.Count ? nextIndex : 0;
            for (int visited = 0; visited < snapshot.Count; visited++)
            {
                var document = snapshot[index];
                if (++index == snapshot.Count)
                    index = 0;
                if (document == null)
                {
                    Unregister(document);
                    continue;
                }

                if (membershipChanged && !documents.Contains(document))
                    continue;

                try
                {
                    if (document.RunScheduledWork(now, remaining > 0) && --remaining == 0)
                        nextIndex = index;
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
