using System;
using System.Collections.Generic;
using Buraqueira_Tools;
using Rhino.Geometry;
using Xunit;

namespace Glaux_Tools.Tests
{
    public class PillOutlineTests
    {
        [Fact]
        public void IsometricCube_ClassifiesExactly6OuterSilhouetteAnd3InnerCreases()
        {
            // Cubo unitário [0,1]^3 com 12 arestas explícitas (cada uma compartilhada por 2 faces ortogonais)
            var p000 = new Point3d(0, 0, 0);
            var p100 = new Point3d(1, 0, 0);
            var p110 = new Point3d(1, 1, 0);
            var p010 = new Point3d(0, 1, 0);
            var p001 = new Point3d(0, 0, 1);
            var p101 = new Point3d(1, 0, 1);
            var p111 = new Point3d(1, 1, 1);
            var p011 = new Point3d(0, 1, 1);

            var nxP = new Vector3d(1, 0, 0);
            var nxN = new Vector3d(-1, 0, 0);
            var nyP = new Vector3d(0, 1, 0);
            var nyN = new Vector3d(0, -1, 0);
            var nzP = new Vector3d(0, 0, 1);
            var nzN = new Vector3d(0, 0, -1);

            var edges = new[]
            {
                // Base (Z=0)
                new PillOutlineEdge(p000, p100, nzN, nyN, false, false),
                new PillOutlineEdge(p100, p110, nzN, nxP, false, false),
                new PillOutlineEdge(p110, p010, nzN, nyP, false, false),
                new PillOutlineEdge(p010, p000, nzN, nxN, false, false),
                // Topo (Z=1)
                new PillOutlineEdge(p001, p101, nzP, nyN, false, false),
                new PillOutlineEdge(p101, p111, nzP, nxP, false, false),
                new PillOutlineEdge(p111, p011, nzP, nyP, false, false),
                new PillOutlineEdge(p011, p001, nzP, nxN, false, false),
                // Verticais
                new PillOutlineEdge(p000, p001, nyN, nxN, false, false),
                new PillOutlineEdge(p100, p101, nyN, nxP, false, false),
                new PillOutlineEdge(p110, p111, nxP, nyP, false, false),
                new PillOutlineEdge(p010, p011, nyP, nxN, false, false)
            };

            var data = new PillOutlineMeshData(null, edges, isClosedSolid: true, BoundingBox.Empty);
            double invSqrt3 = 1.0 / Math.Sqrt(3.0);
            var viewDir = new Vector3d(invSqrt3, -invSqrt3, invSqrt3);

            var outer = new List<Line>();
            var inner = new List<Line>();
            PillOutlineEngine.ClassifyEdges(data, viewDir, Point3d.Origin, isPerspective: false, creaseAngleDeg: 20.0, outer, inner);

            Assert.Equal(6, outer.Count); // Hexágono externo da silhueta
            Assert.Equal(3, inner.Count); // Y interno visível voltado para a câmera (3 traseiras ocultadas)
        }

        [Fact]
        public void Smooth24SidedCylinder_Produces2VerticalSilhouettesAnd0InternalSideSeams()
        {
            // Cilindro com 24 faces laterais (ângulo entre faces = 15° < 20°):
            // apenas as 2 arestas verticais de transição frente/verso devem aparecer como silhueta externa,
            // e nenhuma costura vertical interna deve ser desenhada.
            const int n = 24;
            var edges = new List<PillOutlineEdge>(n);
            for (int i = 0; i < n; i++)
            {
                double aEdge = (2.0 * Math.PI * i) / n;
                double aPrev = (2.0 * Math.PI * (i - 0.5)) / n;
                double aNext = (2.0 * Math.PI * (i + 0.5)) / n;

                var p0 = new Point3d(Math.Cos(aEdge), Math.Sin(aEdge), 0.0);
                var p1 = new Point3d(Math.Cos(aEdge), Math.Sin(aEdge), 5.0);
                var nPrev = new Vector3d(Math.Cos(aPrev), Math.Sin(aPrev), 0.0);
                var nNext = new Vector3d(Math.Cos(aNext), Math.Sin(aNext), 0.0);
                edges.Add(new PillOutlineEdge(p0, p1, nPrev, nNext, false, false));
            }

            var data = new PillOutlineMeshData(null, edges.ToArray(), isClosedSolid: true, BoundingBox.Empty);
            double vl = Math.Sqrt(1.0 + 0.25 * 0.25 + 0.4 * 0.4);
            var viewDir = new Vector3d(1.0 / vl, 0.25 / vl, 0.4 / vl);

            var outer = new List<Line>();
            var inner = new List<Line>();
            PillOutlineEngine.ClassifyEdges(data, viewDir, Point3d.Origin, isPerspective: false, creaseAngleDeg: 20.0, outer, inner);

            Assert.Equal(2, outer.Count);
            Assert.Empty(inner);
        }

        [Fact]
        public void NakedEdges_AlwaysClassifiedAsOuterContour()
        {
            var edges = new[]
            {
                new PillOutlineEdge(new Point3d(0, 0, 0), new Point3d(1, 0, 0), Vector3d.ZAxis, Vector3d.ZAxis, true, false),
                new PillOutlineEdge(new Point3d(1, 0, 0), new Point3d(1, 1, 0), Vector3d.ZAxis, Vector3d.ZAxis, true, false),
                new PillOutlineEdge(new Point3d(1, 1, 0), new Point3d(0, 1, 0), Vector3d.ZAxis, Vector3d.ZAxis, true, false),
                new PillOutlineEdge(new Point3d(0, 1, 0), new Point3d(0, 0, 0), Vector3d.ZAxis, Vector3d.ZAxis, true, false)
            };

            var data = new PillOutlineMeshData(null, edges, isClosedSolid: false, BoundingBox.Empty);
            var outer = new List<Line>();
            var inner = new List<Line>();
            PillOutlineEngine.ClassifyEdges(data, Vector3d.ZAxis, Point3d.Origin, false, 20.0, outer, inner);

            Assert.Equal(4, outer.Count);
            Assert.Empty(inner);
        }

        [Fact]
        public void GlobalOuterMode_InteriorWallOnSlab_DemotesInteriorSilhouettesToInner()
        {
            // Laje externa [0..10]x[0..10]x[0..1] + parede/bloco interno [4..6]x[4..6]x[1..2] no meio da laje
            PillOutlineMeshData slab = MakeBoxMeshData(0, 0, 0, 10, 10, 1);
            PillOutlineMeshData innerWall = MakeBoxMeshData(4, 4, 1, 6, 6, 2);

            double vl = Math.Sqrt(0.15 * 0.15 + 0.15 * 0.15 + 1.0);
            var viewDir = new Vector3d(0.15 / vl, -0.15 / vl, 1.0 / vl);

            var outerLocal = new List<Line>();
            var innerLocal = new List<Line>();
            PillOutlineEngine.ClassifyScene(
                new[] { slab, innerWall }, viewDir, Point3d.Origin, false, 20.0,
                PillOutlineBoundaryMode.LocalSilhouette, outerLocal, innerLocal);

            var outerGlobal = new List<Line>();
            var innerGlobal = new List<Line>();
            PillOutlineEngine.ClassifyScene(
                new[] { slab, innerWall }, viewDir, Point3d.Origin, false, 20.0,
                PillOutlineBoundaryMode.GlobalOuter, outerGlobal, innerGlobal);

            // No modo Local, os dois blocos produzem 6 + 6 = 12 arestas externas
            Assert.Equal(12, outerLocal.Count);
            // No modo GlobalOuter, o bloco interno está 100% dentro da projeção da laje -> rebaixado para Inner!
            Assert.Equal(6, outerGlobal.Count);
            Assert.True(innerGlobal.Count >= 12, $"Esperava >= 12 arestas internas (3 da laje + 9 do bloco interno), obteve {innerGlobal.Count}");
        }

        [Fact]
        public void ClipMeshDataToPlane_ClipsHorizontalVerticalAndAngledSectionsCleanly()
        {
            PillOutlineMeshData cube = MakeBoxMeshData(0, 0, 0, 2, 2, 2);

            // 1) Corte horizontal (planta em Z=1, mantendo Z <= 1 -> normal -Z)
            PillOutlineMeshData clippedPlan = PillOutlineEngine.ClipMeshDataToPlane(cube, new Point3d(0, 0, 1), new Vector3d(0, 0, -1));
            Assert.NotEmpty(clippedPlan.Edges);
            Assert.All(clippedPlan.Edges, e =>
            {
                Assert.True(e.P0.Z <= 1.001 && e.P1.Z <= 1.001, $"Aresta acima do corte Z=1: {e.P0.Z}, {e.P1.Z}");
            });

            // 2) Corte vertical inclinado a 45° passando pelo centro (1,1,1)
            double s = 1.0 / Math.Sqrt(2.0);
            PillOutlineMeshData clippedAngled = PillOutlineEngine.ClipMeshDataToPlane(cube, new Point3d(1, 1, 1), new Vector3d(s, -s, 0));
            Assert.NotEmpty(clippedAngled.Edges);
            Assert.NotEmpty(clippedAngled.Triangles);
        }

        [Fact]
        public void PillClippingPlaneMath_ResolvesDefaultOffsetFlipAndAngles()
        {
            // Padrão sem entrada: planta Z=1.5 com normal -Z
            Assert.True(PillClippingPlaneMath.ResolvePlane(null, offset: 0.0, flip: false, out Plane plDef));
            Assert.InRange(plDef.Origin.Z, 1.499, 1.501);
            Assert.True(plDef.ZAxis.Z < -0.99);

            // Offset +0.5 ao longo da normal (-Z) -> Z = 1.0, e Flip inverte normal para +Z
            Assert.True(PillClippingPlaneMath.ResolvePlane(1.5, offset: 0.5, flip: true, out Plane plFlip));
            Assert.InRange(plFlip.Origin.Z, 0.999, 1.001);
            Assert.True(plFlip.ZAxis.Z > 0.99);

            // Corte vertical inclinado 30°
            Assert.True(PillClippingPlaneMath.ResolvePlane("Angle=30", offset: 0.0, flip: false, out Plane plAng));
            Assert.InRange(Math.Abs(plAng.ZAxis.Z), 0.0, 1e-6);

            // "none" desliga
            Assert.False(PillClippingPlaneMath.ResolvePlane("none", offset: 0.0, flip: false, out _));
        }

        private static PillOutlineMeshData MakeBoxMeshData(double x0, double y0, double z0, double x1, double y1, double z1)
        {
            var p000 = new Point3d(x0, y0, z0);
            var p100 = new Point3d(x1, y0, z0);
            var p110 = new Point3d(x1, y1, z0);
            var p010 = new Point3d(x0, y1, z0);
            var p001 = new Point3d(x0, y0, z1);
            var p101 = new Point3d(x1, y0, z1);
            var p111 = new Point3d(x1, y1, z1);
            var p011 = new Point3d(x0, y1, z1);

            var nxP = new Vector3d(1, 0, 0);
            var nxN = new Vector3d(-1, 0, 0);
            var nyP = new Vector3d(0, 1, 0);
            var nyN = new Vector3d(0, -1, 0);
            var nzP = new Vector3d(0, 0, 1);
            var nzN = new Vector3d(0, 0, -1);

            var edges = new[]
            {
                new PillOutlineEdge(p000, p100, nzN, nyN, false, false),
                new PillOutlineEdge(p100, p110, nzN, nxP, false, false),
                new PillOutlineEdge(p110, p010, nzN, nyP, false, false),
                new PillOutlineEdge(p010, p000, nzN, nxN, false, false),
                new PillOutlineEdge(p001, p101, nzP, nyN, false, false),
                new PillOutlineEdge(p101, p111, nzP, nxP, false, false),
                new PillOutlineEdge(p111, p011, nzP, nyP, false, false),
                new PillOutlineEdge(p011, p001, nzP, nxN, false, false),
                new PillOutlineEdge(p000, p001, nyN, nxN, false, false),
                new PillOutlineEdge(p100, p101, nyN, nxP, false, false),
                new PillOutlineEdge(p110, p111, nxP, nyP, false, false),
                new PillOutlineEdge(p010, p011, nyP, nxN, false, false)
            };

            var tris = new[]
            {
                new PillOutlineTriangle(p001, p101, p111), new PillOutlineTriangle(p001, p111, p011), // Top
                new PillOutlineTriangle(p000, p110, p100), new PillOutlineTriangle(p000, p010, p110), // Bottom
                new PillOutlineTriangle(p000, p100, p101), new PillOutlineTriangle(p000, p101, p001), // Front -Y
                new PillOutlineTriangle(p110, p010, p011), new PillOutlineTriangle(p110, p011, p111), // Back +Y
                new PillOutlineTriangle(p100, p110, p111), new PillOutlineTriangle(p100, p111, p101), // Right +X
                new PillOutlineTriangle(p010, p000, p001), new PillOutlineTriangle(p010, p001, p011)  // Left -X
            };

            return new PillOutlineMeshData(null, edges, isClosedSolid: true, BoundingBox.Empty, tris);
        }
    }
}
