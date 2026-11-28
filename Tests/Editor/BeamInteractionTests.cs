using NUnit.Framework;
using Orthoverse.DOM;
using Orthoverse.DOM.Entity;
using Orthoverse.Interaction;
using UnityEngine;

namespace Orthoverse.Tests
{
    public sealed class BeamInteractionTests
    {
        [Test]
        public void PointersShareHoverWithoutSharingSelection()
        {
            var root = new GameObject("Pointer test");
            try
            {
                var beam = root.AddComponent<BeamInteraction>();
                var target = root.AddComponent<AEntity>();
                int enters = 0, exits = 0, selections = 0;
                target.event_over += () => enters++;
                target.event_out += () => exits++;
                target.event_click += () => selections++;

                beam.SetPointerTarget(1, target);
                beam.SetPointerTarget(2, target, select: true);
                beam.RemovePointer(1);
                Assert.That(enters, Is.EqualTo(1));
                Assert.That(exits, Is.Zero);
                Assert.That(selections, Is.EqualTo(1));

                // A selection on a miss is consumed by the miss.
                beam.SetPointerTarget(3, null, select: true);
                beam.SetPointerTarget(3, target);
                beam.RemovePointer(2);
                beam.RemovePointer(3);
                Assert.That(exits, Is.EqualTo(1));
                Assert.That(selections, Is.EqualTo(1));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void RayUsesOwnDocumentElementButRespectsAnotherDocumentInFront()
        {
            int oldElementLayer = DocumentManager.ElementLayer;
            int oldDocumentLayer = DocumentManager.DocumentLayer;
            var root = new GameObject("Ray test");
            try
            {
                DocumentManager.ElementLayer = 9;
                DocumentManager.DocumentLayer = 10;
                var beam = root.AddComponent<BeamInteraction>();
                var front = AddTarget<Document>(root.transform, 5, DocumentManager.DocumentLayer);
                var back = AddTarget<Document>(root.transform, 8, DocumentManager.DocumentLayer);
                var element = AddTarget<AEntity>(root.transform, 8.2f, DocumentManager.ElementLayer);
                element.rootDocument = back;
                int frontSelections = 0, elementSelections = 0;
                front.event_click += () => frontSelections++;
                element.event_click += () => elementSelections++;
                Physics.SyncTransforms();

                var ray = new Ray(Vector3.zero, Vector3.forward);
                beam.UpdatePointer(1, ray, select: true);
                Assert.That(frontSelections, Is.EqualTo(1));
                Assert.That(elementSelections, Is.Zero);

                front.gameObject.SetActive(false);
                Physics.SyncTransforms();
                beam.UpdatePointer(1, ray, select: true);
                Assert.That(elementSelections, Is.EqualTo(1));
            }
            finally
            {
                Object.DestroyImmediate(root);
                DocumentManager.ElementLayer = oldElementLayer;
                DocumentManager.DocumentLayer = oldDocumentLayer;
            }
        }

        private static T AddTarget<T>(Transform root, float depth, int layer) where T : MonoBehaviour
        {
            var target = new GameObject(typeof(T).Name);
            target.layer = layer;
            target.transform.SetParent(root, false);
            target.transform.localPosition = Vector3.forward * depth;
            target.AddComponent<BoxCollider>().isTrigger = true;
            return target.AddComponent<T>();
        }
    }
}
