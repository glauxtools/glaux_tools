using System.Drawing;
using System.Drawing.Drawing2D;

namespace Buraqueira_Tools
{
    public static partial class GlauxToolsIcons
    {
        private static Bitmap _canvasCaptureIcon;
        public static Bitmap CanvasCaptureIcon => _canvasCaptureIcon ?? (_canvasCaptureIcon = DrawCanvasCaptureIcon());

        /// <summary>Ícone 24×24 de captura de canvas com grade quadriculada de transparência + mira de câmera.</summary>
        private static Bitmap DrawCanvasCaptureIcon()
        {
            var bmp = new Bitmap(24, 24);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                // Fundo xadrez de transparência dentro da moldura
                Color c1 = Color.FromArgb(235, 241, 248);
                Color c2 = Color.FromArgb(190, 203, 218);
                for (int y = 4; y < 20; y += 4)
                    for (int x = 4; x < 20; x += 4)
                        using (var br = new SolidBrush(((x + y) / 4) % 2 == 0 ? c1 : c2))
                            g.FillRectangle(br, x, y, 4, 4);

                // Mini-cápsula de componente sobre o fundo transparente
                using (var compBr = new SolidBrush(Color.FromArgb(30, 41, 59)))
                    g.FillRectangle(compBr, 7, 9, 10, 6);
                using (var accentBr = new SolidBrush(Color.FromArgb(14, 165, 233)))
                    g.FillRectangle(accentBr, 7, 9, 3, 6);

                // Cantoneiras de enquadramento (camera crop marks)
                using (var pen = new Pen(Color.FromArgb(14, 165, 233), 2f))
                {
                    g.DrawLines(pen, new[] { new Point(2, 7), new Point(2, 2), new Point(7, 2) });
                    g.DrawLines(pen, new[] { new Point(17, 2), new Point(22, 2), new Point(22, 7) });
                    g.DrawLines(pen, new[] { new Point(2, 17), new Point(2, 22), new Point(7, 22) });
                    g.DrawLines(pen, new[] { new Point(17, 22), new Point(22, 22), new Point(22, 17) });
                }
            }
            return bmp;
        }
    }
}
