using System.Collections.Generic;

namespace Orthoverse.DOM.Entity
{
    public sealed class ARing : PlanarPrimitive
    {
        private static readonly string[] Properties =
            { "radiusInner", "radiusOuter", "segmentsTheta", "segmentsPhi", "thetaStart", "thetaLength" };

        protected override string Primitive => "ring";
        protected override IReadOnlyList<string> GeometryProperties => Properties;
    }
}
