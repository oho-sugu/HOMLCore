using System.Threading;
using Cysharp.Threading.Tasks;
using UniGLTF;
using UniVRM10;
using UnityEngine;

namespace Orthoverse.DOM.Component
{
    public sealed class VRMModel : GltfModel
    {
        public override void initialize() => name = "vrm-model";

        public override ComponentBase newComponent()
        {
            var component = new VRMModel();
            component.initialize();
            return component;
        }

        protected override async UniTask<GameObject> ImportModel(GltfData data, CancellationToken token)
        {
            var instance = await Vrm10.LoadGltfDataAsync(data, canLoadVrm0X: true, ct: token);
            return instance != null ? instance.gameObject : null;
        }
    }
}
