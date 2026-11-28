using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Buraqueira_Tools.Core.CanvasStudio;
using Xunit;

namespace Glaux_Tools.Tests
{
    public class CanvasStudioTests
    {
        [Fact]
        public void ComputeSafeScale_RespectsRequestedScaleAndClampsHugeCanvases()
        {
            float s1 = CanvasCaptureEngine.ComputeSafeScale(new RectangleF(0, 0, 800, 400), 2.0f, 24, out int w1, out int h1, out bool c1);
            Assert.Equal(2.0f, s1, 3);
            Assert.False(c1);
            Assert.Equal(1648, w1);
            Assert.Equal(848, h1);

            float s2 = CanvasCaptureEngine.ComputeSafeScale(new RectangleF(0, 0, 10000, 8000), 3.0f, 24, out int w2, out int h2, out bool c2);
            Assert.True(c2);
            Assert.True(s2 < 3.0f);
            Assert.True(w2 <= CanvasCaptureEngine.MaxDimensionPx);
            Assert.True(h2 <= CanvasCaptureEngine.MaxDimensionPx);
            Assert.True((long)w2 * h2 <= CanvasCaptureEngine.MaxTotalPixels);
        }

        [Fact]
        public void TrimTransparent_CropsEmptyBordersAndAppliesUniformPadding()
        {
            using (var src = new Bitmap(200, 120, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(src))
                {
                    g.Clear(Color.Transparent);
                    using (var br = new SolidBrush(Color.FromArgb(255, 14, 165, 233)))
                        g.FillRectangle(br, 60, 40, 50, 30);
                }

                using (Bitmap trimmed = CanvasCaptureEngine.TrimTransparent(src, 10))
                {
                    Assert.NotNull(trimmed);
                    Assert.Equal(70, trimmed.Width);  // 50 + 2*10
                    Assert.Equal(50, trimmed.Height); // 30 + 2*10
                    // Cantos continuam 100% transparentes
                    Assert.Equal(0, trimmed.GetPixel(0, 0).A);
                    // Centro contém o retângulo azul opaco
                    Assert.Equal(255, trimmed.GetPixel(35, 25).A);
                }
            }
        }

        [Fact]
        public void SuggestFilePath_UsesDocumentFolderAndPngExtension()
        {
            string p = CanvasCaptureEngine.SuggestFilePath(@"C:\Projetos\Teatro.gh", "canvas", false);
            Assert.Equal(@"C:\Projetos\Teatro_canvas.png", p);
            Assert.EndsWith(".png", CanvasCaptureEngine.SuggestFilePath(null, "selecao", true));
        }

        [Fact]
        public void CanvasStudioIcons_AndPresets_InitializeCleanly()
        {
            Assert.NotNull(Buraqueira_Tools.GlauxToolsIcons.CanvasCaptureIcon);
            Assert.Equal(24, Buraqueira_Tools.GlauxToolsIcons.CanvasCaptureIcon.Width);
            Assert.Equal(24, Buraqueira_Tools.GlauxToolsIcons.CanvasCaptureIcon.Height);
            Assert.Equal(5, CanvasUtilities.GroupPresets.Length);
        }
    }
}
