using System.Collections.Generic;
using Orthoverse.DOM.Component;

namespace Orthoverse.DOM.Entity
{
    public sealed class AText : EntityBase
    {
        private static Dictionary<string, ComponentAttribute> aliases;

        public override void initialize()
        {
            if (aliases == null)
            {
                attrAlias = new Dictionary<string, ComponentAttribute>();
                addComponentMapping("text", "value");
                addComponentMapping("text", "color");
                addComponentMapping("text", "width");
                addComponentMapping("text", "height");
                addComponentMapping("text", "align");
                addComponentMapping("text", "baseline");
                addComponentMapping("text", "wrapCount");
                aliases = attrAlias;
            }

            attrAlias = aliases;
            components.Add("text", ComponentTemplate.getComponent("text"));
        }

        public override void Construct() => gameObject.name = "A-TEXT";
    }
}
