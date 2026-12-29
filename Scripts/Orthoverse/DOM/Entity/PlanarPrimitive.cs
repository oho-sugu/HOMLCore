using System.Collections.Generic;
using Orthoverse.DOM.Component;

namespace Orthoverse.DOM.Entity
{
    public abstract class PlanarPrimitive : EntityBase
    {
        private static readonly Dictionary<string, Dictionary<string, ComponentAttribute>> aliases =
            new Dictionary<string, Dictionary<string, ComponentAttribute>>();

        protected abstract string Primitive { get; }
        protected abstract IReadOnlyList<string> GeometryProperties { get; }
        protected virtual string Geometry => Primitive;
        protected virtual string DefaultShader => "standard";

        public sealed override void initialize()
        {
            if (!aliases.TryGetValue(Primitive, out attrAlias))
            {
                attrAlias = new Dictionary<string, ComponentAttribute>();
                foreach (var property in GeometryProperties)
                    addComponentMapping("geometry", property);
                addComponentMapping("material", "color");
                addComponentMapping("material", "src");
                addComponentMapping("material", "shader");
                aliases.Add(Primitive, attrAlias);
            }

            var material = (Material)ComponentTemplate.getComponent("material");
            material.DefaultShader = DefaultShader;
            components.Add("material", material);
            var geometry = ComponentTemplate.getComponent("geometry");
            geometry.addAttribute("primitive", Geometry);
            components.Add("geometry", geometry);
        }

        public sealed override void Construct() => gameObject.name = "A-" + Primitive.ToUpperInvariant();
    }
}
