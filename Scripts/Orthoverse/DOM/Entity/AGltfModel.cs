using System.Collections.Generic;
using Orthoverse.DOM.Component;

namespace Orthoverse.DOM.Entity
{
    public sealed class AGltfModel : EntityBase
    {
        private static Dictionary<string, ComponentAttribute> aliases;

        public override void initialize()
        {
            if (aliases == null)
            {
                attrAlias = new Dictionary<string, ComponentAttribute>();
                addComponentMapping("gltf-model", "src");
                aliases = attrAlias;
            }

            attrAlias = aliases;
            components.Add("gltf-model", ComponentTemplate.getComponent("gltf-model"));
        }

        public override void Construct() => gameObject.name = "A-GLTF-MODEL";
    }
}
