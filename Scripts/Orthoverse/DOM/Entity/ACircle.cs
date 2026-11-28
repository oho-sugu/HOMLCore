using System.Collections.Generic;

namespace Orthoverse.DOM.Entity
{
    public sealed class ACircle : PlanarPrimitive
    {
        private static readonly string[] Properties = { "radius", "segments", "thetaStart", "thetaLength" };

        protected override string Primitive => "circle";
        protected override IReadOnlyList<string> GeometryProperties => Properties;
    }
}
