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
    }
}
