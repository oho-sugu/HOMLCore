using System;
using Orthoverse.DOM;
using Unity.Profiling;
using UnityEngine;

namespace Orthoverse
{
    /// <summary>Applies a distance-based script budget to the documents under a DocumentManager.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(DocumentManager))]
    public sealed class DocumentProximityController : MonoBehaviour
    {
        private const double CheckIntervalSeconds = 0.25;
        private static readonly ProfilerMarker ProximityMarker = new ProfilerMarker("HOML.DocumentProximity.Check");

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

            using var sample = ProximityMarker.Auto();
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
            var distanceSquared = DistanceSquaredToBounds(document, viewerPosition);
            document.SetProximityScriptSchedule(
                distanceSquared >= sleepDistanceSquared,
                distanceSquared > nearDistanceSquared ? reducedUpdateInterval : 0);
            applied = true;
        }

        private static float DistanceSquaredToBounds(Document document, Vector3 viewerPosition)
        {
            var matrix = document.transform.localToWorldMatrix;
            var bounds = document.bounds;
            var center = matrix.MultiplyPoint3x4(bounds.center);
            var extents = bounds.extents;
            // Enclose the transformed bounds so rotated or scaled content never sleeps early.
            var worldExtents = new Vector3(
                Mathf.Abs(matrix.m00) * extents.x + Mathf.Abs(matrix.m01) * extents.y + Mathf.Abs(matrix.m02) * extents.z,
                Mathf.Abs(matrix.m10) * extents.x + Mathf.Abs(matrix.m11) * extents.y + Mathf.Abs(matrix.m12) * extents.z,
                Mathf.Abs(matrix.m20) * extents.x + Mathf.Abs(matrix.m21) * extents.y + Mathf.Abs(matrix.m22) * extents.z);
            var offset = viewerPosition - center;
            var outside = new Vector3(
                Mathf.Max(0f, Mathf.Abs(offset.x) - worldExtents.x),
                Mathf.Max(0f, Mathf.Abs(offset.y) - worldExtents.y),
                Mathf.Max(0f, Mathf.Abs(offset.z) - worldExtents.z));
            return outside.sqrMagnitude;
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
