using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Orthoverse.DOM
{
    internal sealed class DocumentUpdateScheduler : IPlayerLoopItem
    {
        private static DocumentUpdateScheduler current;

        private readonly HashSet<Document> documents = new HashSet<Document>();
        private readonly List<Document> frame = new List<Document>();

        internal static void Register(Document document)
        {
            if (current == null)
            {
                var scheduler = new DocumentUpdateScheduler();
                PlayerLoopHelper.AddAction(PlayerLoopTiming.LastUpdate, scheduler);
                current = scheduler;
            }
            current.documents.Add(document);
        }

        internal static void Unregister(Document document) => current?.documents.Remove(document);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => current = null;

        public bool MoveNext()
        {
            if (current != this)
                return false;

            var now = Time.unscaledTimeAsDouble;
            frame.AddRange(documents);
            try
            {
                foreach (var document in frame)
                {
                    if (document == null)
                    {
                        documents.Remove(document);
                        continue;
                    }

                    if (!documents.Contains(document))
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
            }
            finally
            {
                frame.Clear();
            }

            if (documents.Count != 0)
                return true;

            current = null;
            return false;
        }
    }
}
