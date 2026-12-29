using System.Collections.Generic;
using UnityEngine;

namespace Orthoverse.DOM.Component
{
    internal static class OctahedronGeometry
    {
        private static readonly Vector3[] Equator =
            { Vector3.right, Vector3.back, Vector3.left, Vector3.forward };

        internal static void Build(Mesh mesh, float radius, int segments)
        {
            var vertexCount = 4 * (segments + 1) * (segments + 2);
            var vertices = new List<Vector3>(vertexCount);
            var normals = new List<Vector3>(vertexCount);
            var uv = new List<Vector2>(vertexCount);
            var triangles = new List<int>(24 * segments * segments);

            for (int wedge = 0; wedge < Equator.Length; wedge++)
            {
                var first = Equator[wedge];
                var second = Equator[(wedge + 1) % Equator.Length];
                var centerU = Mathf.Repeat(0.375f - wedge * 0.25f, 1);
                AddFace(Vector3.up, first, second, centerU);
                AddFace(Vector3.down, second, first, centerU);
            }

            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);

            void AddFace(Vector3 pole, Vector3 left, Vector3 right, float centerU)
            {
                var start = vertices.Count;
                var faceNormal = Vector3.Cross(left - pole, right - pole).normalized;
                for (int row = 0; row <= segments; row++)
                {
                    var t = (float)row / segments;
                    for (int column = 0; column <= row; column++)
                    {
                        var s = (float)column / segments;
                        var direction = (pole * (1 - t) + left * (t - s) + right * s).normalized;
                        var u = row == 0 ? centerU : 0.5f + Mathf.Atan2(direction.z, direction.x) / (2 * Mathf.PI);
                        u += Mathf.Round(centerU - u);
                        vertices.Add(direction * radius);
                        normals.Add(segments == 1 ? faceNormal : direction);
                        uv.Add(new Vector2(u, 0.5f + Mathf.Asin(direction.y) / Mathf.PI));

                        if (column == row)
                            continue;
                        var previousRow = start + row * (row - 1) / 2;
                        var current = previousRow + row + column;
                        triangles.Add(previousRow + column);
                        triangles.Add(current);
                        triangles.Add(current + 1);
                        if (column + 1 < row)
                        {
                            triangles.Add(previousRow + column);
                            triangles.Add(current + 1);
                            triangles.Add(previousRow + column + 1);
                        }
                    }
                }
            }
        }
    }
}
