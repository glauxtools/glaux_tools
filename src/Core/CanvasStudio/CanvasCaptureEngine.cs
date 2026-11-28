using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Grasshopper.GUI.Canvas;
using Grasshopper.Kernel;

namespace Buraqueira_Tools.Core.CanvasStudio
{
    public enum CanvasCaptureScope
    {
        FullCanvas = 0,
        Selection = 1,
        VisibleViewport = 2
    }

    public enum CanvasBackgroundMode
    {
        Transparent = 0,
        White = 1,
        Dark = 2,
        CurrentCanvas = 3
    }

    public sealed class CanvasCaptureOptions
    {
        public CanvasCaptureScope Scope { get; set; } = CanvasCaptureScope.FullCanvas;
        public CanvasBackgroundMode Background { get; set; } = CanvasBackgroundMode.Transparent;
        public float Scale { get; set; } = 2.0f;
        public int Padding { get; set; } = 24;
        public bool HideSelectionHighlight { get; set; } = true;
        public bool AutoCropTransparent { get; set; } = true;
    }

    public sealed class CanvasCaptureResult : IDisposable
    {
        public Bitmap Image { get; set; }
        public int Width => Image?.Width ?? 0;
        public int Height => Image?.Height ?? 0;
        public float AppliedScale { get; set; }
        public bool ScaleWasClamped { get; set; }
        public string Message { get; set; } = "";

        public void Dispose()
        {
            Image?.Dispose();
            Image = null;
        }
    }

    /// <summary>
    /// Motor de captura de alta resolução do Canvas do Grasshopper (Rhino 8) com suporte nativo
    /// a fundo 100% transparente (canal Alpha real), recorte automático, costura por ladrilhos
    /// (tiles) contra OutOfMemory e cópia de PNG transparente real para a Área de Transferência.
    /// </summary>
    public static class CanvasCaptureEngine
    {
        public const int MaxDimensionPx = 12000;
        public const long MaxTotalPixels = 64_000_000L;
        public const int TileSizePx = 2048;

        public static readonly Color DarkBackgroundColor = Color.FromArgb(24, 28, 36);

        /// <summary>Calcula o retângulo de captura em coordenadas do canvas.</summary>
        public static RectangleF ComputeCaptureBounds(GH_Canvas canvas, CanvasCaptureScope scope, out string error)
        {
            error = null;
            if (canvas == null || canvas.Document == null)
            {
                error = "Nenhum documento aberto no Canvas do Grasshopper.";
                return RectangleF.Empty;
            }

            if (scope == CanvasCaptureScope.VisibleViewport)
            {
                RectangleF vis = canvas.Viewport.VisibleRegion;
                if (vis.Width <= 1f || vis.Height <= 1f)
                {
                    error = "Área visível do viewport inválida.";
                    return RectangleF.Empty;
                }
                return vis;
            }

            bool onlySelection = scope == CanvasCaptureScope.Selection;
            if (onlySelection && canvas.Document.SelectedCount == 0)
            {
                error = "Nenhum objeto selecionado no Canvas.";
                return RectangleF.Empty;
            }

            RectangleF bb = canvas.Document.BoundingBox(onlySelection);
            if (bb.IsEmpty || bb.Width <= 1f || bb.Height <= 1f)
            {
                error = onlySelection ? "Seleção sem área válida." : "O Canvas está vazio.";
                return RectangleF.Empty;
            }

            // Margem de segurança em unidades de canvas para sombras, badges e fios curvos fora da bbox nominal
            const float canvasMargin = 28f;
            bb.Inflate(canvasMargin, canvasMargin);
            return bb;
        }

        /// <summary>Calcula escala segura para nunca estourar o limite de memória do GDI+.</summary>
        public static float ComputeSafeScale(
            RectangleF canvasBounds,
            float requestedScale,
            int paddingPx,
            out int widthPx,
            out int heightPx,
            out bool clamped,
            int maxDim = MaxDimensionPx,
            long maxPixels = MaxTotalPixels)
        {
            float scale = Math.Max(0.25f, Math.Min(4.0f, requestedScale));
            int pad = Math.Max(0, paddingPx);
            clamped = false;

            double rawW = Math.Max(1.0, canvasBounds.Width);
            double rawH = Math.Max(1.0, canvasBounds.Height);

            double targetW = rawW * scale + 2.0 * pad;
            double targetH = rawH * scale + 2.0 * pad;

            if (targetW > maxDim || targetH > maxDim)
            {
                double fW = (maxDim - 2.0 * pad) / rawW;
                double fH = (maxDim - 2.0 * pad) / rawH;
                double f = Math.Max(0.1, Math.Min(fW, fH));
                if (f < scale) { scale = (float)f; clamped = true; }
                targetW = rawW * scale + 2.0 * pad;
                targetH = rawH * scale + 2.0 * pad;
            }

            if (targetW * targetH > maxPixels)
            {
                // Ajusta a escala descontando a margem fixa (2*pad) para garantir widthPx * heightPx <= maxPixels
                double avail = Math.Max(1.0, maxPixels - 2.0 * pad * (targetW + targetH));
                double ratio = Math.Sqrt(avail / Math.Max(1.0, (rawW * scale) * (rawH * scale)));
                scale = (float)Math.Max(0.1, scale * Math.Min(1.0, ratio * 0.995));
                clamped = true;
                targetW = rawW * scale + 2.0 * pad;
                targetH = rawH * scale + 2.0 * pad;
            }

            widthPx = Math.Max(1, (int)Math.Floor(targetW));
            heightPx = Math.Max(1, (int)Math.Floor(targetH));
            return scale;
        }

        /// <summary>Renderiza o Canvas do Grasshopper em um Bitmap 32bpp ARGB.</summary>
        public static CanvasCaptureResult Capture(GH_Canvas canvas, CanvasCaptureOptions options)
        {
            options = options ?? new CanvasCaptureOptions();
            var result = new CanvasCaptureResult();

            RectangleF bounds = ComputeCaptureBounds(canvas, options.Scope, out string err);
            if (err != null)
            {
                result.Message = err;
                return result;
            }

            int pad = Math.Max(0, options.Padding);
            float scale = ComputeSafeScale(bounds, options.Scale, pad, out int totalW, out int totalH, out bool clamped);
            result.AppliedScale = scale;
            result.ScaleWasClamped = clamped;

            Color bgColor;
            switch (options.Background)
            {
                case CanvasBackgroundMode.White: bgColor = Color.White; break;
                case CanvasBackgroundMode.Dark: bgColor = DarkBackgroundColor; break;
                case CanvasBackgroundMode.CurrentCanvas: bgColor = GH_Skin.canvas_back; break;
                default: bgColor = Color.Transparent; break;
            }

            // Salva estado da seleção e do skin para restaurar integralmente no finally
            List<IGH_DocumentObject> prevSelected = null;
            if (options.HideSelectionHighlight && canvas.Document.SelectedCount > 0)
            {
                prevSelected = canvas.Document.SelectedObjects().ToList();
                canvas.Document.DeselectAll();
            }

            bool prevMono = GH_Skin.canvas_mono;
            Color prevMonoColor = GH_Skin.canvas_mono_color;
            Color prevBack = GH_Skin.canvas_back;
            Color prevGrid = GH_Skin.canvas_grid;
            Color prevEdge = GH_Skin.canvas_edge;
            Color prevShade = GH_Skin.canvas_shade;

            Bitmap stitched = null;
            try
            {
                if (options.Background != CanvasBackgroundMode.CurrentCanvas)
                {
                    GH_Skin.canvas_mono = true;
                    GH_Skin.canvas_mono_color = bgColor;
                    GH_Skin.canvas_back = bgColor;
                    GH_Skin.canvas_grid = Color.Transparent;
                    GH_Skin.canvas_edge = Color.Transparent;
                    GH_Skin.canvas_shade = Color.Transparent;
                }

                // Origem em coordenadas de canvas descontando a margem em pixels
                float originX = bounds.Left - pad / scale;
                float originY = bounds.Top - pad / scale;

                stitched = new Bitmap(totalW, totalH, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(stitched))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.Clear(bgColor);

                    for (int ty = 0; ty < totalH; ty += TileSizePx)
                    {
                        int th = Math.Min(TileSizePx, totalH - ty);
                        for (int tx = 0; tx < totalW; tx += TileSizePx)
                        {
                            int tw = Math.Min(TileSizePx, totalW - tx);

                            float tileCanvasLeft = originX + tx / scale;
                            float tileCanvasTop = originY + ty / scale;

                            var vp = new GH_Viewport(
                                new Point(
                                    (int)Math.Round(-tileCanvasLeft * scale),
                                    (int)Math.Round(-tileCanvasTop * scale)),
                                scale)
                            {
                                Width = tw,
                                Height = th
                            };
                            vp.ComputeProjection();

                            using (Bitmap tile = canvas.GenerateHiResImageTile(vp, bgColor))
                            {
                                if (tile != null)
                                    g.DrawImageUnscaled(tile, tx, ty);
                            }
                        }
                    }
                }

                if (options.Background == CanvasBackgroundMode.Transparent && options.AutoCropTransparent)
                {
                    Bitmap trimmed = TrimTransparent(stitched, pad);
                    if (trimmed != null && !ReferenceEquals(trimmed, stitched))
                    {
                        stitched.Dispose();
                        stitched = trimmed;
                    }
                }

                result.Image = stitched;
                stitched = null;
                result.Message = $"Capturado {result.Width} × {result.Height} px ({scale:0.##}×)" +
                                 (clamped ? " [escala ajustada automaticamente]" : "");
                return result;
            }
            catch (Exception ex)
            {
                stitched?.Dispose();
                result.Message = $"Erro ao capturar canvas: {ex.Message}";
                return result;
            }
            finally
            {
                GH_Skin.canvas_mono = prevMono;
                GH_Skin.canvas_mono_color = prevMonoColor;
                GH_Skin.canvas_back = prevBack;
                GH_Skin.canvas_grid = prevGrid;
                GH_Skin.canvas_edge = prevEdge;
                GH_Skin.canvas_shade = prevShade;

                if (prevSelected != null)
                {
                    foreach (IGH_DocumentObject obj in prevSelected)
                    {
                        if (obj?.Attributes != null)
                            obj.Attributes.Selected = true;
                    }
                }

                canvas.Refresh();
            }
        }

        /// <summary>
        /// Recorta bordas totalmente transparentes (Alpha == 0) usando LockBits rápido
        /// e aplica uma margem uniforme em pixels ao redor do conteúdo real.
        /// </summary>
        public static Bitmap TrimTransparent(Bitmap source, int paddingPx)
        {
            if (source == null) return null;
            int w = source.Width;
            int h = source.Height;
            if (w <= 2 || h <= 2) return source;

            BitmapData data = source.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int minX = w, minY = h, maxX = -1, maxY = -1;
            try
            {
                int stride = data.Stride;
                byte[] row = new byte[stride];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * stride), row, 0, stride);
                    for (int x = 0; x < w; x++)
                    {
                        if (row[x * 4 + 3] > 2)
                        {
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }
                    }
                }
            }
            finally
            {
                source.UnlockBits(data);
            }

            if (maxX < minX || maxY < minY) return source;

            int pad = Math.Max(0, paddingPx);
            int cropW = maxX - minX + 1;
            int cropH = maxY - minY + 1;
            int outW = cropW + 2 * pad;
            int outH = cropH + 2 * pad;

            var output = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(output))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.Clear(Color.Transparent);
                g.DrawImage(source, new Rectangle(pad, pad, cropW, cropH), new Rectangle(minX, minY, cropW, cropH), GraphicsUnit.Pixel);
            }
            return output;
        }

        /// <summary>
        /// Copia o Bitmap para a Área de Transferência preservando transparência PNG real
        /// (Figma, Canva, PowerPoint, Photoshop, Word, Notion, Discord) + fallback branco para apps legados.
        /// </summary>
        public static void CopyPngToClipboard(Bitmap bmp)
        {
            if (bmp == null) return;

            var data = new DataObject();

            // 1) Formato PNG com canal Alpha real (mantido vivo em MemoryStream no DataObject)
            var pngStream = new MemoryStream();
            bmp.Save(pngStream, ImageFormat.Png);
            pngStream.Position = 0;
            data.SetData("PNG", false, pngStream);

            // 2) Fallback Bitmap com fundo branco para programas que não leem formato "PNG"
            var whiteFallback = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(whiteFallback))
            {
                g.Clear(Color.White);
                g.DrawImageUnscaled(bmp, 0, 0);
            }
            data.SetData(DataFormats.Bitmap, true, whiteFallback);

            Clipboard.SetDataObject(data, true);
        }

        /// <summary>Salva o Bitmap como PNG garantindo criação do diretório pai.</summary>
        public static string SavePng(Bitmap bmp, string filePath)
        {
            if (bmp == null) throw new ArgumentNullException(nameof(bmp));
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("Caminho de arquivo vazio.", nameof(filePath));

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            if (!filePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                filePath += ".png";

            bmp.Save(filePath, ImageFormat.Png);
            return filePath;
        }

        /// <summary>Sugere um caminho PNG limpo na pasta do documento .gh (ou Área de Trabalho se não salvo).</summary>
        public static string SuggestFilePath(string documentFilePath, string suffix = "canvas", bool withTimestamp = false)
        {
            string dir = !string.IsNullOrWhiteSpace(documentFilePath)
                ? Path.GetDirectoryName(documentFilePath)
                : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

            if (string.IsNullOrWhiteSpace(dir))
                dir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

            string baseName = !string.IsNullOrWhiteSpace(documentFilePath)
                ? Path.GetFileNameWithoutExtension(documentFilePath)
                : "Grasshopper";

            string stamp = withTimestamp ? "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") : "";
            string cleanSuffix = string.IsNullOrWhiteSpace(suffix) ? "" : "_" + suffix;
            return Path.Combine(dir, $"{baseName}{cleanSuffix}{stamp}.png");
        }
    }
}
