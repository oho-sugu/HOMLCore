using System.Collections.Generic;

namespace Orthoverse.DOM.Entity
{
    public sealed class AImage : PlanarPrimitive
    {
        private static readonly string[] Properties = { "width", "height" };

        protected override string Primitive => "image";
        protected override string Geometry => "plane";
        protected override string DefaultShader => "flat";
        protected override IReadOnlyList<string> GeometryProperties => Properties;
    }
}
