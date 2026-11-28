using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Grasshopper;
using Grasshopper.GUI.Canvas;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;

namespace Buraqueira_Tools.Core.CanvasStudio
{
    /// <summary>
    /// Pilha opcional no Canvas para capturar prints do próprio Canvas do Grasshopper
    /// em PNG transparente (sem fundo), branco, escuro ou padrão, via botão ou menu de contexto.
    /// </summary>
    public class GlauxCanvasCapture_Component : GH_Component
    {
        private string _lastPath = "";
        private string _lastSize = "";
        private string _lastStatus = "Aguardando disparo (Capture = True ou botão direito → Capturar Agora)";

        public GlauxCanvasCapture_Component()
            : base("Glaux Canvas Capture", "CanvasPrint",
                   "Captura o Canvas do Grasshopper em PNG de alta resolução com fundo 100% transparente (sem grade/fundo), branco, escuro ou padrão, copiando com transparência real para Ctrl+V e/ou salvando em disco.",
                   "Glaux Tools", "Visual")
        {
        }

        public override Guid ComponentGuid => new Guid("c4a91001-7e3a-4b11-9c22-8f1d0e4a5b6c");

        public override GH_Exposure Exposure => GH_Exposure.primary;

        protected override Bitmap Icon => GlauxToolsIcons.CanvasCaptureIcon;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddBooleanParameter("Capture", "Cap", "True (ou Button) dispara a captura do Canvas", GH_ParamAccess.item, false);

            int iScope = pManager.AddIntegerParameter("Scope", "Scope", "0 = Canvas inteiro; 1 = Apenas seleção; 2 = Área visível", GH_ParamAccess.item, 0);
            var pScope = (Param_Integer)pManager[iScope];
            pScope.AddNamedValue("Canvas Inteiro", 0);
            pScope.AddNamedValue("Apenas Seleção", 1);
            pScope.AddNamedValue("Área Visível", 2);

            int iBg = pManager.AddIntegerParameter("Background", "Bg", "0 = Transparente (sem fundo); 1 = Branco; 2 = Escuro; 3 = Padrão GH", GH_ParamAccess.item, 0);
            var pBg = (Param_Integer)pManager[iBg];
            pBg.AddNamedValue("Transparente", 0);
            pBg.AddNamedValue("Branco", 1);
            pBg.AddNamedValue("Escuro", 2);
            pBg.AddNamedValue("Padrão GH", 3);

            pManager.AddNumberParameter("Scale", "Scale", "Escala de resolução (1.0 a 4.0; padrão 2.0 = HD)", GH_ParamAccess.item, 2.0);
            pManager.AddIntegerParameter("Padding", "Pad", "Margem limpa em pixels ao redor do recorte", GH_ParamAccess.item, 24);
            pManager.AddBooleanParameter("Hide Selection", "NoSel", "True = oculta temporariamente o brilho verde da seleção no print", GH_ParamAccess.item, true);
            pManager.AddBooleanParameter("Copy Clipboard", "Copy", "True = copia PNG transparente real para a Área de Transferência (Ctrl+V)", GH_ParamAccess.item, true);
            pManager.AddTextParameter("File Path", "Path", "Opcional: caminho do PNG para salvar no disco (vazio = apenas copia ou usa pasta do .gh se terminar em diretório)", GH_ParamAccess.item, "");

            for (int i = 0; i < pManager.ParamCount; i++)
                pManager[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter("File Path", "Path", "Caminho do arquivo PNG salvo (quando salvo em disco)", GH_ParamAccess.item);
            pManager.AddTextParameter("Size", "Size", "Dimensões finais da imagem capturada (L × A px)", GH_ParamAccess.item);
            pManager.AddTextParameter("Status", "Status", "Resumo da última captura realizada", GH_ParamAccess.item);
        }

        protected override void AppendAdditionalComponentMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalComponentMenuItems(menu);
            Menu_AppendSeparator(menu);
            Menu_AppendItem(menu, "Capturar Agora (PNG Sem Fundo → Ctrl+V)", (s, e) => TriggerFromMenu(false));
            Menu_AppendItem(menu, "Abrir Janela de Captura (Glaux Studio)...", (s, e) => TriggerFromMenu(true));
        }

        private void TriggerFromMenu(bool openDialog)
        {
            GH_Canvas cv = Instances.ActiveCanvas;
            if (cv == null) return;
            if (openDialog)
            {
                using (var dlg = new GlauxCanvasCaptureDialog(cv))
                    dlg.ShowDialog(Instances.DocumentEditor);
                return;
            }

            var opts = new CanvasCaptureOptions
            {
                Scope = cv.Document != null && cv.Document.SelectedCount > 0 ? CanvasCaptureScope.Selection : CanvasCaptureScope.FullCanvas,
                Background = CanvasBackgroundMode.Transparent,
                Scale = 2.0f,
                Padding = 24,
                HideSelectionHighlight = true,
                AutoCropTransparent = true
            };
            using (CanvasCaptureResult res = CanvasCaptureEngine.Capture(cv, opts))
            {
                if (res.Image != null)
                {
                    CanvasCaptureEngine.CopyPngToClipboard(res.Image);
                    _lastSize = $"{res.Width} × {res.Height} px";
                    _lastStatus = $"Copiado (Ctrl+V): {res.Message}";
                }
                else
                {
                    _lastStatus = res.Message;
                }
            }
            ExpireSolution(true);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            bool trigger = false;
            int scopeIdx = 0, bgIdx = 0, padding = 24;
            double scale = 2.0;
            bool hideSel = true, copyClip = true;
            string filePath = "";

            DA.GetData(0, ref trigger);
            DA.GetData(1, ref scopeIdx);
            DA.GetData(2, ref bgIdx);
            DA.GetData(3, ref scale);
            DA.GetData(4, ref padding);
            DA.GetData(5, ref hideSel);
            DA.GetData(6, ref copyClip);
            DA.GetData(7, ref filePath);

            if (trigger)
            {
                GH_Canvas cv = Instances.ActiveCanvas;
                if (cv == null)
                {
                    _lastStatus = "Canvas inativo.";
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, _lastStatus);
                }
                else
                {
                    var opts = new CanvasCaptureOptions
                    {
                        Scope = (CanvasCaptureScope)Math.Max(0, Math.Min(2, scopeIdx)),
                        Background = (CanvasBackgroundMode)Math.Max(0, Math.Min(3, bgIdx)),
                        Scale = (float)Math.Max(0.25, Math.Min(4.0, scale)),
                        Padding = Math.Max(0, padding),
                        HideSelectionHighlight = hideSel,
                        AutoCropTransparent = bgIdx == 0
                    };

                    using (CanvasCaptureResult res = CanvasCaptureEngine.Capture(cv, opts))
                    {
                        if (res.Image == null)
                        {
                            _lastStatus = res.Message;
                            AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, res.Message);
                        }
                        else
                        {
                            _lastSize = $"{res.Width} × {res.Height} px";
                            if (copyClip)
                                CanvasCaptureEngine.CopyPngToClipboard(res.Image);

                            if (!string.IsNullOrWhiteSpace(filePath))
                            {
                                string target = Directory.Exists(filePath)
                                    ? Path.Combine(filePath, Path.GetFileName(CanvasCaptureEngine.SuggestFilePath(cv.Document?.FilePath, "canvas", true)))
                                    : filePath;
                                _lastPath = CanvasCaptureEngine.SavePng(res.Image, target);
                                _lastStatus = $"Salvo em {Path.GetFileName(_lastPath)} ({_lastSize})" + (copyClip ? " + Ctrl+V" : "");
                            }
                            else
                            {
                                _lastStatus = (copyClip ? "Copiado para Ctrl+V: " : "Capturado: ") + res.Message;
                            }
                        }
                    }
                }
            }

            DA.SetData(0, _lastPath);
            DA.SetData(1, _lastSize);
            DA.SetData(2, _lastStatus);
        }
    }
}
