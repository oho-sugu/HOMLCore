using System.Collections.Generic;
using Orthoverse.DOM.Component;

namespace Orthoverse.DOM.Entity
{
    public sealed class AVrmModel : EntityBase
    {
        private static Dictionary<string, ComponentAttribute> aliases;

        public override void initialize()
        {
            if (aliases == null)
            {
                attrAlias = new Dictionary<string, ComponentAttribute>();
                addComponentMapping("vrm-model", "src");
                aliases = attrAlias;
            }

            attrAlias = aliases;
            components.Add("vrm-model", ComponentTemplate.getComponent("vrm-model"));
        }

        public override void Construct() => gameObject.name = "A-VRM-MODEL";
    }
}
