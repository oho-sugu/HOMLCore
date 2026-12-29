using System.Collections.Generic;

namespace Orthoverse.DOM.Entity
{
    public sealed class ACurvedImage : PlanarPrimitive
    {
        private static readonly string[] Properties =
            { "radius", "height", "segmentsRadial", "segmentsHeight", "openEnded", "thetaStart", "thetaLength" };

        protected override string Primitive => "curvedimage";
        protected override string DefaultShader => "flat";
        protected override IReadOnlyList<string> GeometryProperties => Properties;
    }
}
