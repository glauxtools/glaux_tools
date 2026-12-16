using System;
using Buraqueira_Tools;
using Rhino.Geometry;
using Xunit;

namespace Glaux_Tools.Tests
{
    public class PillViewGeneratorTests
    {
        private static double Len(Vector3d v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        private static Vector3d Norm(Vector3d v) { double l = Len(v); return new Vector3d(v.X / l, v.Y / l, v.Z / l); }
        private static double Dot(Vector3d a, Vector3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        private static Vector3d Cross(Vector3d a, Vector3d b) =>
            new Vector3d(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        [Fact]
        public void ComputeOrthonormalFrame_And_SafeIntermediateUp_HoldForAllCanonicalTransitions()
        {
            var modelDirs = new[]
            {
                new Vector3d(0, 1, 0),
                new Vector3d(1, 0, 0),
                new Vector3d(1, 1, 0),
                new Vector3d(-0.6, 0.8, 0)
            };

            foreach (var rawDir in modelDirs)
            {
                Vector3d uF = Norm(rawDir);
                Vector3d uZ = new Vector3d(0, 0, 1);
                Vector3d uR = Norm(Cross(uF, uZ));
                Vector3d uB = -uF;
                Vector3d uL = -uR;

                Vector3d isoNE = Norm(uR + uF + uZ);
                Vector3d isoNW = Norm(uL + uF + uZ);
                Vector3d isoSE = Norm(uR + uB + uZ);
                Vector3d isoSW = Norm(uL + uB + uZ);
                Vector3d persp = Norm(uR * 0.85 + uF * 0.85 + uZ * 0.65);

                var views = new (Vector3d dir, Vector3d up)[]
                {
                    (-isoNE, uZ), (-isoNW, uZ), (-isoSE, uZ), (-isoSW, uZ),
                    (-uF, uZ), (-uB, uZ), (-uL, uZ), (-uR, uZ),
                    (-uZ, uF), (uZ, -uF), (-persp, uZ)
                };

                foreach (var fromV in views)
                {
                    foreach (var toV in views)
                    {
                        PillViewCameraMath.ComputeOrthonormalCameraFrame(
                            toV.dir, toV.dir, toV.up,
                            out Vector3d camX, out Vector3d camUp, out Vector3d camDir);

                        // Base ortonormal destra: camX ⊥ camUp ⊥ camDir e Cross(camX, camUp) == -camDir
                        Assert.InRange(Len(camX), 0.999, 1.001);
                        Assert.InRange(Len(camUp), 0.999, 1.001);
                        Assert.InRange(Len(camDir), 0.999, 1.001);
                        Assert.True(Math.Abs(Dot(camX, camUp)) < 1e-6);
                        Assert.True(Math.Abs(Dot(camX, camDir)) < 1e-6);
                        Assert.True(Math.Abs(Dot(camUp, camDir)) < 1e-6);
                        Vector3d camZ = Cross(camX, camUp);
                        Assert.True(Dot(camZ, -camDir) > 0.999);

                        // Pivô intermediário estritamente ortogonal tanto a fromDir quanto a toDir
                        Vector3d safeUp = PillViewCameraMath.ComputeSafeIntermediateUp(fromV.dir, camDir, camX);
                        Assert.InRange(Len(safeUp), 0.999, 1.001);
                        Assert.True(Math.Abs(Dot(safeUp, fromV.dir)) < 1e-6,
                            $"safeUp {safeUp} não é ortogonal a fromDir {fromV.dir}");
                        Assert.True(Math.Abs(Dot(safeUp, camDir)) < 1e-6,
                            $"safeUp {safeUp} não é ortogonal a camDir {camDir}");
                    }
                }
            }
        }

        [Fact]
        public void DetectDominantAxisAngleFromSegments_RotatedBuilding_AlignsIsometricAndOrthogonalCameras()
        {
            double trueAngleDeg = 11.5;
            double trueAngleRad = trueAngleDeg * Math.PI / 180.0;
            double c = Math.Cos(trueAngleRad), s = Math.Sin(trueAngleRad);

            // Arestas horizontais de um volume em L rotacionado em +11.5°
            var localEdges = new (double dx, double dy)[]
            {
                (20, 0), (0, 12), (-20, 0), (0, -7), (12, 0), (0, -5)
            };
            var worldEdges = new System.Collections.Generic.List<(double dx, double dy)>();
            foreach (var e in localEdges)
            {
                worldEdges.Add((e.dx * c - e.dy * s, e.dx * s + e.dy * c));
            }

            double detectedRad = PillViewCameraMath.DetectDominantAxisAngleFromSegments(worldEdges);
            double detectedDeg = detectedRad * 180.0 / Math.PI;
            Assert.InRange(Math.Abs(detectedDeg - trueAngleDeg), 0.0, 0.1);

            // Verifica que uF, uR e a isométrica NE ficam exatamente alinhados às paredes rotacionadas
            Vector3d uF = PillViewCameraMath.FrontVectorFromAxisAngle(detectedRad);
            Vector3d uZ = new Vector3d(0, 0, 1);
            Vector3d uR = Norm(Cross(uF, uZ));
            Vector3d wallX = new Vector3d(c, s, 0);
            Vector3d wallY = new Vector3d(-s, c, 0);

            Assert.True(Dot(uR, wallX) > 0.9999, "Eixo Right (uR) da câmera deve alinhar ao eixo X da parede rotacionada");
            Assert.True(Dot(uF, wallY) > 0.9999, "Eixo Front (uF) da câmera deve alinhar ao eixo Y da parede rotacionada");

            // Isométrica NE: exatamente 45° entre uR e uF, com elevação 35.264° (sin = 1/√3)
            Vector3d isoNE = Norm(uR + uF + uZ);
            double elevDeg = Math.Asin(isoNE.Z) * 180.0 / Math.PI;
            Assert.InRange(Math.Abs(elevDeg - 35.264), 0.0, 0.05);
            Assert.InRange(Math.Abs(Dot(isoNE, uR) - Dot(isoNE, uF)), 0.0, 1e-6);
        }

        [Fact]
        public void DetectDominantAxisAngleFromSegments_AxisAligned_SnapsToWorldXY()
        {
            var edges = new (double dx, double dy)[] { (10, 0), (0, 6), (-10, 0), (0, -6) };
            double rad = PillViewCameraMath.DetectDominantAxisAngleFromSegments(edges);
            Assert.Equal(0.0, rad);

            Vector3d uF = PillViewCameraMath.FrontVectorFromAxisAngle(rad);
            Assert.InRange(Math.Abs(uF.X), 0.0, 1e-12);
            Assert.InRange(Math.Abs(uF.Y - 1.0), 0.0, 1e-12);
        }

        [Fact]
        public void TryParseCutPlane_SupportsPlanLateralAngledSliceAndNone()
        {
            var bbox = new BoundingBox(new Point3d(0, 0, 0), new Point3d(20, 10, 9));
            var front = new Vector3d(0, 1, 0);

            Assert.False(PillViewCameraMath.TryParseCutPlane("none", bbox, front, new Vector3d(0, 0, -1), out _));
            Assert.False(PillViewCameraMath.TryParseCutPlane("-", bbox, front, new Vector3d(0, 0, -1), out _));

            // Planta por altura Z (número ou "Z=1.5"): normal -Z mantém Z <= 1.5
            Assert.True(PillViewCameraMath.TryParseCutPlane(1.5, bbox, front, new Vector3d(0, 0, -1), out Plane plZ));
            Assert.InRange(plZ.Origin.Z, 1.499, 1.501);
            Assert.True(plZ.ZAxis.Z < -0.99);

            // Corte lateral X=5 olhando para +X: normal +X mantém X >= 5
            Assert.True(PillViewCameraMath.TryParseCutPlane("X=5.0", bbox, front, new Vector3d(1, 0, 0), out Plane plX));
            Assert.InRange(plX.Origin.X, 4.999, 5.001);
            Assert.True(plX.ZAxis.X > 0.99);

            // Corte perpendicular à câmera no meio ("Slice=0.5") para câmera lateral (-1, 0, 0)
            Assert.True(PillViewCameraMath.TryParseCutPlane("Slice=0.5", bbox, front, new Vector3d(-1, 0, 0), out Plane plSlice));
            Assert.InRange(plSlice.Origin.X, 9.99, 10.01);
            Assert.True(plSlice.ZAxis.X < -0.99);

            // Corte vertical inclinado ("Angle=45")
            Assert.True(PillViewCameraMath.TryParseCutPlane("Angle=45", bbox, front, new Vector3d(1, -1, 0), out Plane plAng));
            Assert.InRange(Math.Abs(plAng.ZAxis.Z), 0.0, 1e-6);
            Assert.True(Dot(plAng.ZAxis, Norm(new Vector3d(1, -1, 0))) > 0.99);
        }
    }
}
