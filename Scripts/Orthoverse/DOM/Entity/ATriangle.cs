using System.Collections.Generic;

namespace Orthoverse.DOM.Entity
{
    public sealed class ATriangle : PlanarPrimitive
    {
        private static readonly string[] Properties = { "vertexA", "vertexB", "vertexC" };

        protected override string Primitive => "triangle";
        protected override IReadOnlyList<string> GeometryProperties => Properties;
    }
}
