using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Grasshopper.GUI.Canvas;
using Grasshopper.Kernel;

namespace Buraqueira_Tools.Core.CanvasStudio
{
    /// <summary>
    /// Janela interativa em tema escuro para configurar e exportar/copiar prints do Canvas
    /// em PNG transparente, branco, escuro ou fiel ao canvas atual.
    /// </summary>
    public sealed class GlauxCanvasCaptureDialog : Form
    {
        private readonly GH_Canvas _canvas;
        private readonly ComboBox _cmbScope;
        private readonly ComboBox _cmbBackground;
        private readonly ComboBox _cmbScale;
        private readonly NumericUpDown _numPadding;
        private readonly CheckBox _chkHideSelection;
        private readonly CheckBox _chkAutoCrop;
        private readonly Label _lblEstimate;
        private readonly Label _lblStatus;

        public GlauxCanvasCaptureDialog(GH_Canvas canvas)
        {
            _canvas = canvas;
            Text = "Glaux Studio — Captura do Canvas (PNG Transparente)";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(460, 355);
            BackColor = Color.FromArgb(24, 28, 36);
            ForeColor = Color.FromArgb(236, 240, 245);
            Font = new Font("Segoe UI", 9.5f);

            var lblTitle = new Label
            {
                Text = "Captura de Alta Resolução do Canvas",
                Font = new Font("Segoe UI", 12f, FontStyle.Bold),
                ForeColor = Color.FromArgb(56, 189, 248),
                Location = new Point(18, 14),
                AutoSize = true
            };
            Controls.Add(lblTitle);

            int y = 52;
            _cmbScope = AddRowCombo("Escopo:", y, new[]
            {
                "Canvas inteiro",
                "Apenas seleção",
                "Área visível na tela"
            }, canvas?.Document?.SelectedCount > 0 ? 1 : 0);

            y += 36;
            _cmbBackground = AddRowCombo("Fundo:", y, new[]
            {
                "Transparente (sem fundo — Alpha PNG)",
                "Branco limpo",
                "Escuro (Apresentação)",
                "Fundo padrão do Grasshopper"
            }, 0);

            y += 36;
            _cmbScale = AddRowCombo("Resolução:", y, new[]
            {
                "1× (Original)",
                "2× (HD — Recomendado)",
                "3× (Ultra)",
                "4× (Impressão)"
            }, 1);

            y += 36;
            Controls.Add(new Label { Text = "Margem (px):", Location = new Point(18, y + 4), Width = 120, ForeColor = Color.FromArgb(203, 213, 225) });
            _numPadding = new NumericUpDown
            {
                Location = new Point(146, y),
                Width = 90,
                Minimum = 0,
                Maximum = 200,
                Value = 24,
                BackColor = Color.FromArgb(35, 41, 52),
                ForeColor = Color.White
            };
            Controls.Add(_numPadding);

            _lblEstimate = new Label
            {
                Location = new Point(248, y + 4),
                Width = 195,
                ForeColor = Color.FromArgb(148, 163, 184),
                TextAlign = ContentAlignment.MiddleRight
            };
            Controls.Add(_lblEstimate);

            y += 38;
            _chkHideSelection = new CheckBox
            {
                Text = "Ocultar destaque verde da seleção no print",
                Checked = true,
                Location = new Point(18, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(226, 232, 240)
            };
            Controls.Add(_chkHideSelection);

            y += 26;
            _chkAutoCrop = new CheckBox
            {
                Text = "Recortar sobras vazias automaticamente (com fundo transparente)",
                Checked = true,
                Location = new Point(18, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(226, 232, 240)
            };
            Controls.Add(_chkAutoCrop);

            y += 38;
            var btnCopy = MakeButton("Copiar PNG (Ctrl+V)", new Point(18, y), 140, Color.FromArgb(14, 165, 233));
            var btnSave = MakeButton("Salvar PNG...", new Point(166, y), 130, Color.FromArgb(16, 185, 129));
            var btnQuick = MakeButton("Salvar Rápido", new Point(304, y), 138, Color.FromArgb(99, 102, 241));

            btnCopy.Click += (s, e) => ExecuteCapture(copyClipboard: true, promptSave: false, quickSave: false);
            btnSave.Click += (s, e) => ExecuteCapture(copyClipboard: false, promptSave: true, quickSave: false);
            btnQuick.Click += (s, e) => ExecuteCapture(copyClipboard: true, promptSave: false, quickSave: true);

            Controls.Add(btnCopy);
            Controls.Add(btnSave);
            Controls.Add(btnQuick);

            _lblStatus = new Label
            {
                Location = new Point(18, y + 46),
                Width = 424,
                Height = 36,
                ForeColor = Color.FromArgb(148, 163, 184),
                Text = "Pronto. Dica: 'Copiar PNG' preserva transparência real no Figma, Canva e PowerPoint."
            };
            Controls.Add(_lblStatus);

            _cmbScope.SelectedIndexChanged += (s, e) => UpdateEstimate();
            _cmbScale.SelectedIndexChanged += (s, e) => UpdateEstimate();
            _numPadding.ValueChanged += (s, e) => UpdateEstimate();
            UpdateEstimate();
        }

        private ComboBox AddRowCombo(string label, int y, string[] items, int selectedIndex)
        {
            Controls.Add(new Label { Text = label, Location = new Point(18, y + 4), Width = 120, ForeColor = Color.FromArgb(203, 213, 225) });
            var cmb = new ComboBox
            {
                Location = new Point(146, y),
                Width = 296,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(35, 41, 52),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            cmb.Items.AddRange(items);
            cmb.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, selectedIndex));
            Controls.Add(cmb);
            return cmb;
        }

        private static Button MakeButton(string text, Point loc, int width, Color accent)
        {
            var btn = new Button
            {
                Text = text,
                Location = loc,
                Size = new Size(width, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = accent,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 0;
            return btn;
        }

        private CanvasCaptureOptions BuildOptions()
        {
            float scale = _cmbScale.SelectedIndex + 1;
            return new CanvasCaptureOptions
            {
                Scope = (CanvasCaptureScope)_cmbScope.SelectedIndex,
                Background = (CanvasBackgroundMode)_cmbBackground.SelectedIndex,
                Scale = scale,
                Padding = (int)_numPadding.Value,
                HideSelectionHighlight = _chkHideSelection.Checked,
                AutoCropTransparent = _chkAutoCrop.Checked
            };
        }

        private void UpdateEstimate()
        {
            var opts = BuildOptions();
            RectangleF bounds = CanvasCaptureEngine.ComputeCaptureBounds(_canvas, opts.Scope, out string err);
            if (err != null)
            {
                _lblEstimate.Text = err;
                _lblEstimate.ForeColor = Color.FromArgb(251, 191, 36);
                return;
            }
            CanvasCaptureEngine.ComputeSafeScale(bounds, opts.Scale, opts.Padding, out int w, out int h, out bool clamped);
            _lblEstimate.Text = $"~{w} × {h} px" + (clamped ? " (auto)" : "");
            _lblEstimate.ForeColor = Color.FromArgb(148, 163, 184);
        }

        private void ExecuteCapture(bool copyClipboard, bool promptSave, bool quickSave)
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                var opts = BuildOptions();
                using (CanvasCaptureResult res = CanvasCaptureEngine.Capture(_canvas, opts))
                {
                    if (res.Image == null)
                    {
                        _lblStatus.ForeColor = Color.FromArgb(248, 113, 113);
                        _lblStatus.Text = res.Message;
                        return;
                    }

                    if (copyClipboard)
                        CanvasCaptureEngine.CopyPngToClipboard(res.Image);

                    if (promptSave)
                    {
                        using (var sfd = new SaveFileDialog
                        {
                            Title = "Salvar Print do Canvas (PNG)",
                            Filter = "Imagem PNG (*.png)|*.png",
                            FileName = Path.GetFileName(CanvasCaptureEngine.SuggestFilePath(_canvas?.Document?.FilePath, "canvas", false)),
                            InitialDirectory = Path.GetDirectoryName(CanvasCaptureEngine.SuggestFilePath(_canvas?.Document?.FilePath, "canvas", false))
                        })
                        {
                            if (sfd.ShowDialog(this) == DialogResult.OK)
                            {
                                string saved = CanvasCaptureEngine.SavePng(res.Image, sfd.FileName);
                                _lblStatus.ForeColor = Color.FromArgb(52, 211, 153);
                                _lblStatus.Text = $"Salvo ({res.Width}×{res.Height} px): {Path.GetFileName(saved)}";
                            }
                            else
                            {
                                _lblStatus.ForeColor = Color.FromArgb(148, 163, 184);
                                _lblStatus.Text = "Salvamento cancelado.";
                            }
                        }
                    }
                    else if (quickSave)
                    {
                        string path = CanvasCaptureEngine.SuggestFilePath(_canvas?.Document?.FilePath, "canvas", true);
                        string saved = CanvasCaptureEngine.SavePng(res.Image, path);
                        _lblStatus.ForeColor = Color.FromArgb(52, 211, 153);
                        _lblStatus.Text = $"Salvo e copiado ({res.Width}×{res.Height} px): {Path.GetFileName(saved)}";
                    }
                    else
                    {
                        _lblStatus.ForeColor = Color.FromArgb(56, 189, 248);
                        _lblStatus.Text = $"Copiado para Ctrl+V! {res.Message}";
                    }
                }
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }
    }

    /// <summary>
    /// Janela de diagnóstico do documento .gh: erros, avisos, componentes mais lentos e plugins utilizados,
    /// com navegação por duplo clique diretamente no Canvas.
    /// </summary>
    public sealed class GlauxDiagnosticsDialog : Form
    {
        private readonly GH_Canvas _canvas;
        private readonly ListView _lvIssues;
        private readonly ListView _lvSlow;
        private readonly TextBox _txtSummary;

        public GlauxDiagnosticsDialog(GH_Canvas canvas)
        {
            _canvas = canvas;
            Text = "Glaux Studio — Diagnóstico do Documento (.gh)";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(700, 480);
            MinimumSize = new Size(560, 380);
            BackColor = Color.FromArgb(24, 28, 36);
            ForeColor = Color.FromArgb(236, 240, 245);
            Font = new Font("Segoe UI", 9.5f);

            var tabs = new TabControl { Dock = DockStyle.Fill };

            var tabIssues = new TabPage("Erros & Avisos") { BackColor = Color.FromArgb(24, 28, 36) };
            _lvIssues = CreateListView(new[] { ("Tipo", 70), ("Componente", 180), ("Mensagem", 410) });
            tabIssues.Controls.Add(_lvIssues);

            var tabSlow = new TabPage("Gargalos (Top 15)") { BackColor = Color.FromArgb(24, 28, 36) };
            _lvSlow = CreateListView(new[] { ("Componente", 260), ("Categoria", 150), ("Tempo (ms)", 110), ("% Total", 90) });
            tabSlow.Controls.Add(_lvSlow);

            var tabSummary = new TabPage("Resumo & Plugins") { BackColor = Color.FromArgb(24, 28, 36) };
            _txtSummary = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(30, 36, 46),
                ForeColor = Color.FromArgb(226, 232, 240),
                BorderStyle = BorderStyle.None,
                Font = new Font("Consolas", 9.5f)
            };
            tabSummary.Controls.Add(_txtSummary);

            tabs.TabPages.Add(tabIssues);
            tabs.TabPages.Add(tabSlow);
            tabs.TabPages.Add(tabSummary);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 44, BackColor = Color.FromArgb(18, 22, 29) };
            var lblHint = new Label
            {
                Text = "Dê duplo clique em qualquer linha para ir direto ao componente no Canvas.",
                Location = new Point(12, 13),
                AutoSize = true,
                ForeColor = Color.FromArgb(148, 163, 184)
            };
            var btnRefresh = new Button
            {
                Text = "Atualizar",
                Anchor = AnchorStyles.Right | AnchorStyles.Top,
                Location = new Point(588, 7),
                Size = new Size(96, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(14, 165, 233),
                ForeColor = Color.White
            };
            btnRefresh.FlatAppearance.BorderSize = 0;
            btnRefresh.Click += (s, e) => Populate();

            bottom.Controls.Add(lblHint);
            bottom.Controls.Add(btnRefresh);

            Controls.Add(tabs);
            Controls.Add(bottom);

            _lvIssues.DoubleClick += (s, e) => JumpSelected(_lvIssues);
            _lvSlow.DoubleClick += (s, e) => JumpSelected(_lvSlow);

            Populate();
        }

        private static ListView CreateListView((string Title, int Width)[] cols)
        {
            var lv = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = false,
                BackColor = Color.FromArgb(30, 36, 46),
                ForeColor = Color.FromArgb(236, 240, 245),
                BorderStyle = BorderStyle.None
            };
            foreach (var (title, width) in cols)
                lv.Columns.Add(title, width);
            return lv;
        }

        private void Populate()
        {
            _lvIssues.Items.Clear();
            _lvSlow.Items.Clear();

            CanvasDiagnosticsReport r = CanvasUtilities.CollectDiagnostics(_canvas?.Document);

            foreach (CanvasDiagnosticItem item in r.Issues)
            {
                var lvi = new ListViewItem(new[] { item.Level, item.Name, item.Message })
                {
                    Tag = item.InstanceGuid,
                    ForeColor = item.Level == "ERRO" ? Color.FromArgb(248, 113, 113) : Color.FromArgb(251, 191, 36)
                };
                _lvIssues.Items.Add(lvi);
            }

            foreach (CanvasDiagnosticItem item in r.Slowest)
            {
                var lvi = new ListViewItem(new[]
                {
                    item.Name,
                    item.Category,
                    $"{item.Milliseconds:F1} ms",
                    $"{item.PercentOfTotal:F1}%"
                })
                {
                    Tag = item.InstanceGuid
                };
                _lvSlow.Items.Add(lvi);
            }

            var lines = new System.Text.StringBuilder();
            lines.AppendLine($"Arquivo:        {_canvas?.Document?.DisplayName ?? "(sem documento)"}");
            lines.AppendLine($"Objetos totais: {r.TotalObjects}");
            lines.AppendLine($"Componentes:    {r.TotalComponents}");
            lines.AppendLine($"Grupos:         {r.TotalGroups}");
            lines.AppendLine($"Fios:           {r.TotalWires}");
            lines.AppendLine($"Erros/Avisos:   {r.Issues.Count}");
            lines.AppendLine($"Tempo total:    {r.TotalTimeMs:F1} ms");
            lines.AppendLine();
            lines.AppendLine($"Plugins de terceiros usados ({r.PluginsUsed.Count}):");
            if (r.PluginsUsed.Count == 0)
                lines.AppendLine("  (nenhum plugin externo detectado)");
            else
                foreach (string p in r.PluginsUsed)
                    lines.AppendLine("  • " + p);

            _txtSummary.Text = lines.ToString();
        }

        private void JumpSelected(ListView lv)
        {
            if (lv.SelectedItems.Count == 0 || _canvas?.Document == null) return;
            if (lv.SelectedItems[0].Tag is Guid id)
            {
                IGH_DocumentObject obj = _canvas.Document.FindObject(id, true);
                if (obj != null)
                    CanvasUtilities.FocusObject(_canvas, obj);
            }
        }
    }
}
