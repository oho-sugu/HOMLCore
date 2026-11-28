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
        private static readonly ProfilerMarker ProximityMarker = new ProfilerMarker("HOML.DocumentProximity.Check");

        private Transform viewpoint;
        private float nearDistanceSquared;
        private float sleepDistanceSquared;
        private float wakeDistanceSquared;
        private double reducedUpdateInterval;
        private double nextCheck;
        private double checkInterval;
        private bool applied;

        /// <summary>Sets the viewpoint and distances in Unity world units. Passing null clears this policy.</summary>
        /// <remarks>Set wakeDistance below sleepDistance to keep a sleeping document paused until the viewer moves closer.
        /// Set checkIntervalSeconds to zero to check every frame.</remarks>
        public void Configure(Transform viewer, float nearDistance = 3, float sleepDistance = 12,
            double reducedIntervalSeconds = 0.2, float? wakeDistance = null, double checkIntervalSeconds = 0.25)
        {
            if (!float.IsFinite(nearDistance) || nearDistance < 0)
                throw new ArgumentOutOfRangeException(nameof(nearDistance));
            if (!float.IsFinite(sleepDistance) || sleepDistance <= nearDistance)
                throw new ArgumentOutOfRangeException(nameof(sleepDistance));
            var wake = wakeDistance ?? sleepDistance;
            if (!float.IsFinite(wake) || wake <= nearDistance || wake > sleepDistance)
                throw new ArgumentOutOfRangeException(nameof(wakeDistance));
            if (double.IsNaN(reducedIntervalSeconds) || double.IsInfinity(reducedIntervalSeconds) ||
                reducedIntervalSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(reducedIntervalSeconds));
            if (double.IsNaN(checkIntervalSeconds) || double.IsInfinity(checkIntervalSeconds) || checkIntervalSeconds < 0)
                throw new ArgumentOutOfRangeException(nameof(checkIntervalSeconds));

            viewpoint = viewer;
            nearDistanceSquared = nearDistance * nearDistance;
            sleepDistanceSquared = sleepDistance * sleepDistance;
            wakeDistanceSquared = wake * wake;
            reducedUpdateInterval = reducedIntervalSeconds;
            checkInterval = checkIntervalSeconds;
            nextCheck = 0;
            if (viewpoint == null)
                ClearPolicy();
        }

        private void LateUpdate() => CheckProximity(Time.unscaledTimeAsDouble);

        /// <summary>Immediately rechecks distance after the host moves the viewpoint or scene anchors.</summary>
        public void RefreshNow()
        {
            if (!isActiveAndEnabled)
                return;

            nextCheck = 0;
            CheckProximity(Time.unscaledTimeAsDouble);
        }

        private void CheckProximity(double now)
        {
            if (viewpoint == null)
            {
                ClearPolicy();
                return;
            }

            if (now < nextCheck)
                return;
            nextCheck = now + checkInterval;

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
            document.RefreshScheduledBounds();
            var distanceSquared = DistanceSquaredToBounds(document, viewerPosition);
            var pauseThreshold = document.IsProximityPaused ? wakeDistanceSquared : sleepDistanceSquared;
            document.SetProximityScriptSchedule(
                distanceSquared >= pauseThreshold,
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
