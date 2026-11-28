using Cysharp.Threading.Tasks;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using Orthoverse.DOM.Entity;
using VRM;
using UniGLTF;
using VRMShaders;

namespace Orthoverse.DOM.Component
{
    public class VRMModel : ComponentBase
    {
        private static string _name = "vrm-model";

        public override void initialize(){
            this.name = _name;
        }

        public override ComponentBase newComponent(){
            var c = new VRMModel();
            c.initialize();
            return c;
        }

        public override void Parse(string node){
            ParseUtil.parseAttribute(node, ref attrDic);
        }

        public override void Construct(EntityBase e){
            string objid = attrDic.TryGetValue("obj", out objid) ? objid : "";
            if(e.rootDocument.assetItems.ContainsKey(objid.Replace("#",""))){
                byte[] data = e.rootDocument.assetItems[objid.Replace("#","")];

                e.event_start += entity => Load(entity, data).Forget(Debug.LogException);
            }
        }

        private async UniTask Load(EntityBase entity, byte[] data)
        {
            var lifetime = entity.destroyCancellationToken;
            var instance = await VrmUtility.LoadBytesAsync("", data, new RuntimeOnlyAwaitCaller());
            if (lifetime.IsCancellationRequested)
            {
                Object.Destroy(instance.gameObject);
                return;
            }

            instance.transform.SetParent(entity.transform, false);
            instance.ShowMeshes();
            entity.rootDocument.resetBoxCollider();
        }
    }
}
