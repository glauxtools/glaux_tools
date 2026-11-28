using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Grasshopper;
using Grasshopper.GUI;
using Grasshopper.GUI.Canvas;
using Grasshopper.Kernel;

namespace Buraqueira_Tools.Core.CanvasStudio
{
    /// <summary>
    /// Registra o menu superior "Glaux" na barra principal do Grasshopper E um botão de acesso rápido
    /// na barra de ferramentas do Canvas, aguardando com segurança a criação do handle da janela (RhinoApp.Idle).
    /// </summary>
    public static class GlauxStudioMenu
    {
        private const string MenuName = "GlauxStudioTopMenu";
        private const string ToolbarButtonName = "GlauxStudioToolbarCaptureBtn";
        private static bool _hooked;
        private static bool _attached;

        public static void Install()
        {
            if (_hooked) return;
            _hooked = true;

            Instances.CanvasCreated += OnCanvasCreated;
            try { Rhino.RhinoApp.Idle += OnRhinoIdle; } catch { }
        }

        private static void OnCanvasCreated(GH_Canvas canvas)
        {
            if (canvas == null) return;
            canvas.HandleCreated += (s, e) => TryAttach();
            canvas.DocumentChanged += (s, e) => TryAttach();
            TryAttach();
        }

        private static void OnRhinoIdle(object sender, EventArgs e)
        {
            if (_attached)
            {
                try { Rhino.RhinoApp.Idle -= OnRhinoIdle; } catch { }
                return;
            }
            TryAttach();
        }

        public static void TryAttach()
        {
            if (_attached) return;
            try
            {
                GH_DocumentEditor editor = Instances.DocumentEditor;
                if (editor == null || editor.IsDisposed || !editor.IsHandleCreated) return;

                if (editor.InvokeRequired)
                {
                    editor.BeginInvoke(new Action(TryAttach));
                    return;
                }

                MenuStrip menuStrip = FindMainMenuStrip(editor);
                if (menuStrip == null) return;

                if (!menuStrip.Items.Cast<ToolStripItem>().Any(i => i.Name == MenuName))
                {
                    ToolStripMenuItem root = BuildTopMenu();
                    int insertIdx = menuStrip.Items.Count;
                    for (int i = 0; i < menuStrip.Items.Count; i++)
                    {
                        if (menuStrip.Items[i].Text.Replace("&", "").Equals("Help", StringComparison.OrdinalIgnoreCase))
                        {
                            insertIdx = i;
                            break;
                        }
                    }
                    menuStrip.Items.Insert(insertIdx, root);
                }

                AttachCanvasToolbarButton(editor, menuStrip);

                _attached = true;
                Instances.CanvasCreated -= OnCanvasCreated;
                try { Rhino.RhinoApp.Idle -= OnRhinoIdle; } catch { }
            }
            catch { }
        }

        private static MenuStrip FindMainMenuStrip(GH_DocumentEditor editor)
        {
            if (editor.MainMenuStrip != null) return editor.MainMenuStrip;

            FieldInfo fi = typeof(GH_DocumentEditor).GetField("_MainMenu", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (fi?.GetValue(editor) is MenuStrip ms) return ms;

            return FindControlRecursive<MenuStrip>(editor);
        }

        private static void AttachCanvasToolbarButton(GH_DocumentEditor editor, MenuStrip mainMenu)
        {
            try
            {
                ToolStrip toolbar = null;
                FieldInfo fi = typeof(GH_DocumentEditor).GetField("_CanvasToolbar", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (fi?.GetValue(editor) is ToolStrip ts) toolbar = ts;
                if (toolbar == null)
                    toolbar = FindControlRecursive<ToolStrip>(editor, c => !(c is MenuStrip) && !ReferenceEquals(c, mainMenu));

                if (toolbar == null) return;
                if (toolbar.Items.Cast<ToolStripItem>().Any(i => i.Name == ToolbarButtonName)) return;

                var btn = new ToolStripSplitButton
                {
                    Name = ToolbarButtonName,
                    Image = GlauxToolsIcons.CanvasCaptureIcon,
                    DisplayStyle = ToolStripItemDisplayStyle.Image,
                    ToolTipText = "Glaux Print Sem Fundo (clique = copiar PNG transparente 2×; seta = opções)"
                };
                btn.ButtonClick += (s, e) =>
                {
                    GH_Canvas cv = Instances.ActiveCanvas;
                    bool hasSel = cv?.Document != null && cv.Document.SelectedCount > 0;
                    QuickCopy(hasSel ? CanvasCaptureScope.Selection : CanvasCaptureScope.FullCanvas);
                };

                btn.DropDownItems.Add(new ToolStripMenuItem("Copiar Canvas Sem Fundo (PNG 2×)", GlauxToolsIcons.CanvasCaptureIcon, (s, e) =>
                    QuickCopy(CanvasCaptureScope.FullCanvas)));
                btn.DropDownItems.Add(new ToolStripMenuItem("Copiar Seleção Sem Fundo (PNG 2×)", null, (s, e) =>
                    QuickCopy(CanvasCaptureScope.Selection)));
                btn.DropDownItems.Add(new ToolStripMenuItem("Salvar Print Rápido Sem Fundo (pasta do .gh)", null, (s, e) =>
                    QuickSave()));
                btn.DropDownItems.Add(new ToolStripSeparator());
                btn.DropDownItems.Add(new ToolStripMenuItem("Opções de Captura (Alta Resolução)...", null, (s, e) => OpenCaptureDialog()));
                btn.DropDownItems.Add(new ToolStripMenuItem("Relatório de Erros, Avisos e Gargalos...", null, (s, e) => OpenDiagnosticsDialog()));

                toolbar.Items.Add(new ToolStripSeparator());
                toolbar.Items.Add(btn);
            }
            catch { }
        }

        private static T FindControlRecursive<T>(Control parent, Func<T, bool> predicate = null) where T : Control
        {
            foreach (Control c in parent.Controls)
            {
                if (c is T match && (predicate == null || predicate(match)))
                    return match;
                T child = FindControlRecursive(c, predicate);
                if (child != null) return child;
            }
            return null;
        }

        private static ToolStripMenuItem BuildTopMenu()
        {
            var root = new ToolStripMenuItem("Glaux")
            {
                Name = MenuName,
                Image = GlauxToolsIcons.PluginTabIcon,
                ToolTipText = "Glaux Studio — Captura de Canvas sem fundo, organização e diagnóstico"
            };

            // 1. CAPTURA DO CANVAS
            root.DropDownItems.Add(new ToolStripMenuItem("Copiar Canvas Sem Fundo (PNG 2×)", GlauxToolsIcons.CanvasCaptureIcon, (s, e) =>
                QuickCopy(CanvasCaptureScope.FullCanvas))
            {
                ToolTipText = "Copia o canvas inteiro em PNG com fundo 100% transparente direto para Ctrl+V"
            });

            root.DropDownItems.Add(new ToolStripMenuItem("Copiar Seleção Sem Fundo (PNG 2×)", null, (s, e) =>
                QuickCopy(CanvasCaptureScope.Selection))
            {
                ToolTipText = "Copia apenas os componentes selecionados em PNG transparente (sem brilho verde)"
            });

            root.DropDownItems.Add(new ToolStripMenuItem("Salvar Print Rápido Sem Fundo (pasta do .gh)", null, (s, e) =>
                QuickSave())
            {
                ToolTipText = "Salva PNG transparente 2× na pasta do arquivo .gh atual e copia para Ctrl+V"
            });

            root.DropDownItems.Add(new ToolStripMenuItem("Captura do Canvas (Opções / Alta Resolução)...", GlauxToolsIcons.CanvasCaptureIcon, (s, e) =>
                OpenCaptureDialog()));

            root.DropDownItems.Add(new ToolStripSeparator());

            // 2. ORGANIZAÇÃO & VISUAL DO CANVAS
            var mGroup = new ToolStripMenuItem("Agrupar Seleção com Cor");
            foreach (var (name, color) in CanvasUtilities.GroupPresets)
            {
                string presetName = name;
                Color presetColor = color;
                mGroup.DropDownItems.Add(new ToolStripMenuItem(presetName, MakeSwatch(presetColor), (s, e) =>
                    ShowStatus(CanvasUtilities.GroupSelectionWithPreset(Instances.ActiveCanvas?.Document, presetName, presetColor))));
            }
            root.DropDownItems.Add(mGroup);

            var mAlign = new ToolStripMenuItem("Alinhar & Distribuir Seleção");
            AddAlignItem(mAlign, "Alinhar à Esquerda", CanvasAlignMode.Left);
            AddAlignItem(mAlign, "Alinhar à Direita", CanvasAlignMode.Right);
            AddAlignItem(mAlign, "Alinhar ao Topo", CanvasAlignMode.Top);
            AddAlignItem(mAlign, "Alinhar à Base", CanvasAlignMode.Bottom);
            mAlign.DropDownItems.Add(new ToolStripSeparator());
            AddAlignItem(mAlign, "Distribuir Verticalmente", CanvasAlignMode.DistributeVertical);
            AddAlignItem(mAlign, "Distribuir Horizontalmente", CanvasAlignMode.DistributeHorizontal);
            AddAlignItem(mAlign, "Empilhar Compacto (12 px)", CanvasAlignMode.StackVerticalCompact);
            root.DropDownItems.Add(mAlign);

            var mWires = new ToolStripMenuItem("Fios da Seleção");
            mWires.DropDownItems.Add(new ToolStripMenuItem("Ocultar Fios (Hidden)", null, (s, e) =>
                ShowStatus(CanvasUtilities.SetSelectionWireDisplay(Instances.ActiveCanvas?.Document, GH_ParamWireDisplay.hidden))));
            mWires.DropDownItems.Add(new ToolStripMenuItem("Fios Suaves (Faint)", null, (s, e) =>
                ShowStatus(CanvasUtilities.SetSelectionWireDisplay(Instances.ActiveCanvas?.Document, GH_ParamWireDisplay.faint))));
            mWires.DropDownItems.Add(new ToolStripMenuItem("Fios Padrão (Default)", null, (s, e) =>
                ShowStatus(CanvasUtilities.SetSelectionWireDisplay(Instances.ActiveCanvas?.Document, GH_ParamWireDisplay.@default))));
            root.DropDownItems.Add(mWires);

            var mTheme = new ToolStripMenuItem("Tema Rápido do Canvas");
            var mThemeDefault = new ToolStripMenuItem("Padrão do Grasshopper", null, (s, e) => { CanvasUtilities.ApplyCanvasTheme(CanvasVisualTheme.DefaultGH); ShowStatus("Tema padrão restaurado."); });
            var mThemeClean = new ToolStripMenuItem("Limpo — Apresentação (Sem Grade)", null, (s, e) => { CanvasUtilities.ApplyCanvasTheme(CanvasVisualTheme.CleanPresentation); ShowStatus("Tema Limpo (Apresentação) ativado."); });
            var mThemeDark = new ToolStripMenuItem("Escuro — Dark Studio", null, (s, e) => { CanvasUtilities.ApplyCanvasTheme(CanvasVisualTheme.DarkStudio); ShowStatus("Tema Dark Studio ativado."); });
            mTheme.DropDownOpening += (s, e) =>
            {
                mThemeDefault.Checked = CanvasUtilities.CurrentTheme == CanvasVisualTheme.DefaultGH;
                mThemeClean.Checked = CanvasUtilities.CurrentTheme == CanvasVisualTheme.CleanPresentation;
                mThemeDark.Checked = CanvasUtilities.CurrentTheme == CanvasVisualTheme.DarkStudio;
            };
            mTheme.DropDownItems.AddRange(new ToolStripItem[] { mThemeDefault, mThemeClean, mThemeDark });
            root.DropDownItems.Add(mTheme);
            root.DropDownItems.Add(new ToolStripSeparator());

            // 3. DIAGNÓSTICO & LIMPEZA DO DOCUMENTO
            root.DropDownItems.Add(new ToolStripMenuItem("Ir para Próximo Erro / Aviso", null, (s, e) =>
                ShowStatus(CanvasUtilities.NavigateToNextIssue(Instances.ActiveCanvas))));

            root.DropDownItems.Add(new ToolStripMenuItem("Relatório de Erros, Avisos e Gargalos...", null, (s, e) =>
                OpenDiagnosticsDialog()));

            root.DropDownItems.Add(new ToolStripSeparator());

            root.DropDownItems.Add(new ToolStripMenuItem("Desligar Preview de Tudo (exceto seleção)", null, (s, e) =>
                ShowStatus(CanvasUtilities.DisableAllPreviewsExceptSelection(Instances.ActiveCanvas?.Document))));

            root.DropDownItems.Add(new ToolStripMenuItem("Selecionar Objetos Soltos (Órfãos)", null, (s, e) =>
                ShowStatus(CanvasUtilities.SelectDisconnectedOrphans(Instances.ActiveCanvas?.Document))));

            return root;
        }

        private static void OpenCaptureDialog()
        {
            GH_Canvas cv = Instances.ActiveCanvas;
            if (cv == null) return;
            using (var dlg = new GlauxCanvasCaptureDialog(cv))
                dlg.ShowDialog(Instances.DocumentEditor);
        }

        private static void OpenDiagnosticsDialog()
        {
            GH_Canvas cv = Instances.ActiveCanvas;
            if (cv == null) return;
            var dlg = new GlauxDiagnosticsDialog(cv);
            dlg.Show(Instances.DocumentEditor);
        }

        private static void AddAlignItem(ToolStripMenuItem parent, string label, CanvasAlignMode mode)
        {
            parent.DropDownItems.Add(new ToolStripMenuItem(label, null, (s, e) =>
                ShowStatus(CanvasUtilities.AlignOrDistributeSelection(Instances.ActiveCanvas?.Document, mode))));
        }

        private static void QuickCopy(CanvasCaptureScope scope)
        {
            GH_Canvas cv = Instances.ActiveCanvas;
            if (cv == null) return;
            var opts = new CanvasCaptureOptions
            {
                Scope = scope,
                Background = CanvasBackgroundMode.Transparent,
                Scale = 2.0f,
                Padding = 24,
                HideSelectionHighlight = true,
                AutoCropTransparent = true
            };
            using (CanvasCaptureResult res = CanvasCaptureEngine.Capture(cv, opts))
            {
                if (res.Image == null)
                {
                    ShowStatus(res.Message);
                    return;
                }
                CanvasCaptureEngine.CopyPngToClipboard(res.Image);
                ShowStatus($"PNG transparente copiado! {res.Message}");
            }
        }

        private static void QuickSave()
        {
            GH_Canvas cv = Instances.ActiveCanvas;
            if (cv == null) return;
            bool hasSel = cv.Document != null && cv.Document.SelectedCount > 0;
            var opts = new CanvasCaptureOptions
            {
                Scope = hasSel ? CanvasCaptureScope.Selection : CanvasCaptureScope.FullCanvas,
                Background = CanvasBackgroundMode.Transparent,
                Scale = 2.0f,
                Padding = 24,
                HideSelectionHighlight = true,
                AutoCropTransparent = true
            };
            using (CanvasCaptureResult res = CanvasCaptureEngine.Capture(cv, opts))
            {
                if (res.Image == null)
                {
                    ShowStatus(res.Message);
                    return;
                }
                CanvasCaptureEngine.CopyPngToClipboard(res.Image);
                string path = CanvasCaptureEngine.SuggestFilePath(cv.Document?.FilePath, hasSel ? "selecao" : "canvas", true);
                string saved = CanvasCaptureEngine.SavePng(res.Image, path);
                ShowStatus($"Salvo e copiado ({res.Width}×{res.Height} px): {Path.GetFileName(saved)}");
            }
        }

        private static Bitmap MakeSwatch(Color color)
        {
            var bmp = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                using (var br = new SolidBrush(Color.FromArgb(230, color.R, color.G, color.B)))
                    g.FillRectangle(br, 2, 2, 12, 12);
                using (var pen = new Pen(Color.FromArgb(180, 255, 255, 255), 1f))
                    g.DrawRectangle(pen, 2, 2, 11, 11);
            }
            return bmp;
        }

        private static void ShowStatus(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            try { Rhino.RhinoApp.WriteLine($"[Glaux Studio] {message}"); } catch { }
        }
    }
}
