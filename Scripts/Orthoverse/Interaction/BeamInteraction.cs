using System;
using System.Collections.Generic;
using Orthoverse.DOM;
using Orthoverse.DOM.Entity;
using UnityEngine;

namespace Orthoverse.Interaction
{
    public class BeamInteraction : MonoBehaviour
    {
        private const int LegacyPointer = -1;
        private const float DefaultMaxDistance = 200f;
        private readonly Dictionary<int, MonoBehaviour> targets = new Dictionary<int, MonoBehaviour>();
        private readonly Dictionary<MonoBehaviour, int> hoverCounts = new Dictionary<MonoBehaviour, int>();
        private bool legacySelect;

        /// <summary>Optional host policy checked when selecting and forwarding an entity to JavaScript.</summary>
        public Func<EntityBase, bool> AuthorizeJavaScriptClick { get; set; }

        /// <summary>Updates one host pointer from a ray and an optional selection on this sample.</summary>
        public void UpdatePointer(int pointerId, Ray ray, bool select = false, float maxDistance = DefaultMaxDistance)
        {
            if (!isActiveAndEnabled)
                return;

            EntityBase entity = null;
            Document document = null;
            if (Physics.Raycast(ray, out var elementHit, maxDistance, 1 << DocumentManager.ElementLayer,
                    QueryTriggerInteraction.Collide))
                entity = elementHit.transform.GetComponentInParent<EntityBase>();

            if (Physics.Raycast(ray, out var documentHit, maxDistance, 1 << DocumentManager.DocumentLayer,
                    QueryTriggerInteraction.Collide))
                document = documentHit.transform.GetComponentInParent<Document>();

            if (document != null && !document.isActiveAndEnabled)
                document = null;

            // A document's volume surrounds its own elements. A nearer different document
            // should still block a selection aimed at an element behind it.
            var useEntity = entity != null && entity.isActiveAndEnabled &&
                (document == null || entity.rootDocument == document ||
                elementHit.distance <= documentHit.distance);
            SetPointerTarget(pointerId, useEntity ? (MonoBehaviour)entity : document, select);
        }

        /// <summary>Routes a hit resolved by a host input system. Select is consumed by this sample.</summary>
        public void SetPointerTarget(int pointerId, MonoBehaviour target, bool select = false)
        {
            if (!isActiveAndEnabled)
                return;
            if (target != null && !(target is EntityBase) && !(target is Document))
                throw new ArgumentException("The pointer target must be a HOML entity or document.", nameof(target));

            if (target == null || !target.isActiveAndEnabled)
                target = null;

            targets.TryGetValue(pointerId, out var previous);
            if (!ReferenceEquals(previous, target))
            {
                if (target == null)
                    targets.Remove(pointerId);
                else
                    targets[pointerId] = target;

                var left = RemoveHover(previous);
                var entered = AddHover(target);
                if (left && previous != null)
                    NotifyExit(previous);
                if (entered && IsCurrentTarget(pointerId, target))
                    NotifyEnter(target);
            }

            if (select && IsCurrentTarget(pointerId, target))
                NotifySelect(target);
        }

        public void RemovePointer(int pointerId)
        {
            if (!targets.TryGetValue(pointerId, out var target))
                return;

            targets.Remove(pointerId);
            if (RemoveHover(target) && target != null)
                NotifyExit(target);
        }

        private bool IsCurrentTarget(int pointerId, MonoBehaviour target) =>
            target != null && target.isActiveAndEnabled &&
            targets.TryGetValue(pointerId, out var current) && current == target;

        private bool AddHover(MonoBehaviour target)
        {
            if (target == null)
                return false;

            hoverCounts.TryGetValue(target, out var count);
            hoverCounts[target] = count + 1;
            return count == 0;
        }

        private bool RemoveHover(MonoBehaviour target)
        {
            if (ReferenceEquals(target, null) || !hoverCounts.TryGetValue(target, out var count))
                return false;

            if (count == 1)
                return hoverCounts.Remove(target);

            hoverCounts[target] = count - 1;
            return false;
        }

        private static void NotifyEnter(MonoBehaviour target)
        {
            if (target is EntityBase entity)
                entity.OnOverHandler();
            else if (target is Document document)
                document.OnOverHandler();
        }

        private static void NotifyExit(MonoBehaviour target)
        {
            if (target is EntityBase entity)
                entity.OnOutHandler();
            else if (target is Document document)
                document.OnOutHandler();
        }

        private void NotifySelect(MonoBehaviour target)
        {
            if (target is EntityBase entity)
            {
                if (entity.Select())
                    return;
                if (entity != null && entity.isActiveAndEnabled && entity.rootDocument != null &&
                    !string.IsNullOrEmpty(entity.DocumentId) && CanForwardClick(entity) &&
                    entity != null && entity.isActiveAndEnabled && entity.rootDocument != null)
                    entity.rootDocument.TryQueueJavaScriptClick(entity.DocumentId,
                        () => CanForwardClick(entity));
            }
            else if (target is Document document)
                document.OnClickHandler();
        }

        private bool CanForwardClick(EntityBase entity)
        {
            try
            {
                return this != null && isActiveAndEnabled && AuthorizeJavaScriptClick?.Invoke(entity) == true;
            }
            catch (Exception error)
            {
                Debug.LogException(error, this);
                return false;
            }
        }

        private void OnDisable()
        {
            legacySelect = false;
            if (hoverCounts.Count == 0)
                return;

            var hovered = new List<MonoBehaviour>(hoverCounts.Keys);
            targets.Clear();
            hoverCounts.Clear();
            foreach (var target in hovered)
            {
                if (target != null)
                    NotifyExit(target);
            }
        }

        public void hitCheck(Ray ray)
        {
            var select = legacySelect;
            legacySelect = false;
            UpdatePointer(LegacyPointer, ray, select);
        }

        public void hitCheck(Vector3 origin, Vector3 direction) => hitCheck(new Ray(origin, direction));
        public void SetTrigger(bool trigger) => legacySelect = trigger;
    }
}
