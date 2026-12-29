using System.Collections.Generic;
using Orthoverse.DOM.Component;

namespace Orthoverse.DOM.Entity
{
    public sealed class AOctahedron : EntityBase
    {
        private static Dictionary<string, ComponentAttribute> aliases;

        public override void initialize()
        {
            if (aliases == null)
            {
                attrAlias = new Dictionary<string, ComponentAttribute>();
                addComponentMapping("geometry", "radius");
                addComponentMapping("geometry", "detail");
                addComponentMapping("material", "color");
                addComponentMapping("material", "src");
                addComponentMapping("material", "shader");
                aliases = attrAlias;
            }
            attrAlias = aliases;
            components.Add("material", ComponentTemplate.getComponent("material"));
            var geometry = ComponentTemplate.getComponent("geometry");
            geometry.addAttribute("primitive", "octahedron");
            components.Add("geometry", geometry);
        }

        public override void Construct() => gameObject.name = "A-OCTAHEDRON";
    }
}
