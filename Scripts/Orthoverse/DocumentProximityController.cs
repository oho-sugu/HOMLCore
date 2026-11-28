using System;
using Orthoverse.DOM;
using UnityEngine;

namespace Orthoverse
{
    /// <summary>Applies a distance-based script budget to the documents under a DocumentManager.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(DocumentManager))]
    public sealed class DocumentProximityController : MonoBehaviour
    {
        private const double CheckIntervalSeconds = 0.25;

        private Transform viewpoint;
        private float nearDistanceSquared;
        private float sleepDistanceSquared;
        private double reducedUpdateInterval;
        private double nextCheck;
        private bool applied;

        /// <summary>Sets the viewpoint and distances in Unity world units. Passing null clears this policy.</summary>
        public void Configure(Transform viewer, float nearDistance = 3, float sleepDistance = 12,
            double reducedIntervalSeconds = 0.2)
        {
            if (!float.IsFinite(nearDistance) || nearDistance < 0)
                throw new ArgumentOutOfRangeException(nameof(nearDistance));
            if (!float.IsFinite(sleepDistance) || sleepDistance <= nearDistance)
                throw new ArgumentOutOfRangeException(nameof(sleepDistance));
            if (double.IsNaN(reducedIntervalSeconds) || double.IsInfinity(reducedIntervalSeconds) ||
                reducedIntervalSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(reducedIntervalSeconds));

            viewpoint = viewer;
            nearDistanceSquared = nearDistance * nearDistance;
            sleepDistanceSquared = sleepDistance * sleepDistance;
            reducedUpdateInterval = reducedIntervalSeconds;
            nextCheck = 0;
            if (viewpoint == null)
                ClearPolicy();
        }

        private void LateUpdate()
        {
            if (viewpoint == null)
            {
                ClearPolicy();
                return;
            }

            var now = Time.unscaledTimeAsDouble;
            if (now < nextCheck)
                return;
            nextCheck = now + CheckIntervalSeconds;

            var viewerPosition = viewpoint.position;
            for (int i = 0; i < transform.childCount; i++)
            {
                if (!transform.GetChild(i).TryGetComponent<Container>(out var container))
                    continue;

                var document = container.GetCurrent();
                if (document != null)
                    ApplyPolicy(document, viewerPosition);
            }
        }

        internal bool TryApplyPolicy(Document document)
        {
            if (!isActiveAndEnabled || viewpoint == null)
                return false;

            ApplyPolicy(document, viewpoint.position);
            return true;
        }

        private void ApplyPolicy(Document document, Vector3 viewerPosition)
        {
            var center = document.transform.TransformPoint(document.bounds.center);
            var distanceSquared = (center - viewerPosition).sqrMagnitude;
            document.SetProximityScriptSchedule(
                distanceSquared >= sleepDistanceSquared,
                distanceSquared > nearDistanceSquared ? reducedUpdateInterval : 0);
            applied = true;
        }

        private void OnEnable() => nextCheck = 0;
        private void OnDisable() => ClearPolicy();

        private void ClearPolicy()
        {
            if (!applied)
                return;

            applied = false;
            for (int i = 0; i < transform.childCount; i++)
            {
                if (transform.GetChild(i).TryGetComponent<Container>(out var container) &&
                    container.GetCurrent() is Document document && document != null)
                    document.SetProximityScriptSchedule(false, 0);
            }
        }
    }
}
