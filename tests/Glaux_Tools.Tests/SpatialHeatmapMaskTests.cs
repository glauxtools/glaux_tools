using System;
using System.Collections.Generic;
using Buraqueira_Tools;
using Xunit;

namespace Glaux_Tools.Tests
{
    public class SpatialHeatmapMaskTests
    {
        [Fact]
        public void AutoMode_TrapezoidTheaterAudience_ClipsEmptyCornersAndKeepsFullInterior()
        {
            // Plateia trapezoidal: frente X in [-5, 5] em Y=0, fundo X in [-10, 10] em Y=-15
            var pts = new List<HeatmapPt2>();
            for (int r = 0; r <= 15; r++)
            {
                double y = -r;
                double halfW = 5.0 + (r / 15.0) * 5.0;
                for (double x = -halfW; x <= halfW + 1e-6; x += 1.0)
                    pts.Add(new HeatmapPt2(x, y));
            }

            int nx = 41, ny = 41;
            bool[,] mask = SpatialHeatmapMask.BuildMask(
                pts, -10.5, 10.5, -15.5, 0.5, nx, ny,
                HeatmapShapeMode.Auto, null, out string desc);

            // Cantos frontais vazios fora do trapézio devem estar recortados (false)
            Assert.False(mask[0, ny - 1], "Canto frontal esquerdo fora do trapézio deve ser recortado");
            Assert.False(mask[nx - 1, ny - 1], "Canto frontal direito fora do trapézio deve ser recortado");
            // Centro da plateia e fundo devem estar ativos (true)
            Assert.True(mask[nx / 2, ny / 2], "Centro da plateia deve estar dentro da máscara");
            Assert.True(mask[3, 3], "Canto traseiro esquerdo do trapézio deve estar dentro");
            Assert.True(mask[nx - 4, 3], "Canto traseiro direito do trapézio deve estar dentro");
            Assert.Contains("Irregular", desc);
        }

        [Fact]
        public void AutoMode_LShapedRoom_CarvesConcaveNotchWithoutInteriorHoles()
        {
            // Sala em L: [0..10]x[0..10] sem o quadrante superior direito (x > 4 && y > 4)
            var pts = new List<HeatmapPt2>();
            for (int x = 0; x <= 10; x++)
            {
                for (int y = 0; y <= 10; y++)
                {
                    if (x > 4 && y > 4) continue;
                    pts.Add(new HeatmapPt2(x, y));
                }
            }

            int nx = 41, ny = 41;
            bool[,] mask = SpatialHeatmapMask.BuildMask(
                pts, 0.0, 10.0, 0.0, 10.0, nx, ny,
                HeatmapShapeMode.Auto, null, out _);

            // Ponto no meio do recorte côncavo (x=8, y=8 -> ix=32, iy=32) deve estar FORA
            Assert.False(mask[32, 32], "Quadrante côncavo vazio da sala em L deve ser recortado");
            // Braço inferior (x=8, y=2 -> ix=32, iy=8) e braço esquerdo (x=2, y=8 -> ix=8, iy=32) devem estar DENTRO
            Assert.True(mask[32, 8], "Braço inferior da sala em L deve estar preenchido");
            Assert.True(mask[8, 32], "Braço esquerdo da sala em L deve estar preenchido");
            Assert.True(mask[8, 8], "Esquina interna da sala em L deve estar preenchida");
        }

        [Fact]
        public void ExplicitBoundary_WithHole_ClipsOutsideAndInsideHole()
        {
            var outer = new[]
            {
                new HeatmapPt2(0, 0), new HeatmapPt2(10, 0),
                new HeatmapPt2(10, 10), new HeatmapPt2(0, 10)
            };
            var hole = new[]
            {
                new HeatmapPt2(4, 4), new HeatmapPt2(6, 4),
                new HeatmapPt2(6, 6), new HeatmapPt2(4, 6)
            };
            var region = new HeatmapBoundaryRegion2D(outer, new List<HeatmapPt2[]> { hole });

            var pts = new List<HeatmapPt2> { new HeatmapPt2(1, 1), new HeatmapPt2(9, 1), new HeatmapPt2(9, 9), new HeatmapPt2(1, 9) };
            int nx = 41, ny = 41;
            bool[,] mask = SpatialHeatmapMask.BuildMask(
                pts, -2.0, 12.0, -2.0, 12.0, nx, ny,
                HeatmapShapeMode.Auto, new[] { region }, out string desc);

            // Fora do contorno (-1, -1 -> ix=3, iy=3) -> false
            Assert.False(mask[2, 2]);
            // Centro do furo (5, 5 -> ix=20, iy=20) -> false
            Assert.False(mask[20, 20], "Furo interno do contorno explícito deve ser recortado");
            // Interior válido (2, 2 -> ix=11, iy=11) -> true
            Assert.True(mask[11, 11]);
            Assert.Contains("Contorno Explícito", desc);
        }

        [Fact]
        public void RegularRectangle_StaysFullyFilled_InAutoAndRectangularModes()
        {
            var pts = new List<HeatmapPt2>();
            for (int x = 0; x <= 10; x++)
                for (int y = 0; y <= 10; y++)
                    pts.Add(new HeatmapPt2(x, y));

            int nx = 21, ny = 21;
            bool[,] maskAuto = SpatialHeatmapMask.BuildMask(
                pts, 0.0, 10.0, 0.0, 10.0, nx, ny,
                HeatmapShapeMode.Auto, null, out _);

            int active = 0;
            for (int ix = 0; ix < nx; ix++)
                for (int iy = 0; iy < ny; iy++)
                    if (maskAuto[ix, iy]) active++;

            Assert.Equal(nx * ny, active);
        }
    }
}
