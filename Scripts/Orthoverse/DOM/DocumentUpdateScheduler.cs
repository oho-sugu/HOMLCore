using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Orthoverse.DOM
{
    internal sealed class DocumentUpdateScheduler : IPlayerLoopItem
    {
        private static DocumentUpdateScheduler current;
        private static readonly ProfilerMarker UpdateMarker = new ProfilerMarker("HOML.DocumentScheduler.Update");

        private readonly HashSet<Document> documents = new HashSet<Document>();
        private readonly HashSet<Document> pendingBounds = new HashSet<Document>();
        private readonly List<Document> snapshot = new List<Document>();
        private readonly List<Document> boundsSnapshot = new List<Document>();
        private bool membershipChanged;
        private int nextIndex;
        internal static int ScriptBudget { get; set; } = int.MaxValue;
        internal static TimeSpan? ScriptTimeBudget { get; set; }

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
            current?.pendingBounds.Remove(document);
            if (current != null && current.documents.Remove(document))
                current.membershipChanged = true;
        }

        internal static void MarkBoundsPending(Document document) => current?.pendingBounds.Add(document);

        internal static void ClearBoundsPending(Document document) => current?.pendingBounds.Remove(document);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            current = null;
            ScriptBudget = int.MaxValue;
            ScriptTimeBudget = null;
        }

        public bool MoveNext()
        {
            if (current != this)
                return false;
            if (ScriptBudget == 0 && documents.Count != 0)
            {
                if (pendingBounds.Count != 0)
                    RefreshPausedBounds();
                if (documents.Count != 0)
                    return true;

                current = null;
                return false;
            }

            using var sample = UpdateMarker.Auto();
            var now = Time.unscaledTimeAsDouble;
            if (membershipChanged)
            {
                Document next = null;
                for (int offset = 0; offset < snapshot.Count; offset++)
                {
                    var candidate = snapshot[(nextIndex + offset) % snapshot.Count];
                    if (candidate != null && documents.Contains(candidate))
                    {
                        next = candidate;
                        break;
                    }
                }

                snapshot.Clear();
                snapshot.AddRange(documents);
                nextIndex = next == null ? 0 : snapshot.IndexOf(next);
                membershipChanged = false;
            }

            int remaining = ScriptBudget;
            var timeBudget = ScriptTimeBudget;
            var budgetTicks = timeBudget.GetValueOrDefault().TotalSeconds * Stopwatch.Frequency;
            long scriptTicks = 0;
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
                    document.RefreshScheduledBounds();
                    if (remaining == 0)
                        continue;

                    var started = timeBudget.HasValue ? Stopwatch.GetTimestamp() : 0;
                    if (!document.RunScheduledScripts(now))
                        continue;

                    if (timeBudget.HasValue)
                        scriptTicks += Stopwatch.GetTimestamp() - started;
                    if (--remaining == 0 || (timeBudget.HasValue && scriptTicks >= budgetTicks))
                    {
                        remaining = 0;
                        nextIndex = index;
                    }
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

        private void RefreshPausedBounds()
        {
            using var sample = UpdateMarker.Auto();
            boundsSnapshot.AddRange(pendingBounds);
            try
            {
                foreach (var document in boundsSnapshot)
                {
                    if (document == null)
                    {
                        Unregister(document);
                        continue;
                    }
                    if (!pendingBounds.Contains(document))
                        continue;

                    try
                    {
                        document.RefreshScheduledBounds();
                    }
                    catch (Exception error)
                    {
                        Debug.LogException(error, document);
                    }
                }
            }
            finally
            {
                boundsSnapshot.Clear();
            }
        }
    }
}
