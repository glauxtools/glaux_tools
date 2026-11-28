using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper;
using Grasshopper.GUI.Canvas;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Special;

namespace Buraqueira_Tools.Core.CanvasStudio
{
    public enum CanvasAlignMode
    {
        Left,
        Right,
        Top,
        Bottom,
        DistributeVertical,
        DistributeHorizontal,
        StackVerticalCompact
    }

    public enum CanvasVisualTheme
    {
        DefaultGH,
        CleanPresentation,
        DarkStudio
    }

    public sealed class CanvasDiagnosticItem
    {
        public Guid InstanceGuid { get; set; }
        public string Name { get; set; }
        public string Category { get; set; }
        public string Level { get; set; }
        public string Message { get; set; }
        public double Milliseconds { get; set; }
        public double PercentOfTotal { get; set; }
    }

    public sealed class CanvasDiagnosticsReport
    {
        public int TotalObjects { get; set; }
        public int TotalComponents { get; set; }
        public int TotalGroups { get; set; }
        public int TotalWires { get; set; }
        public double TotalTimeMs { get; set; }
        public List<CanvasDiagnosticItem> Issues { get; } = new List<CanvasDiagnosticItem>();
        public List<CanvasDiagnosticItem> Slowest { get; } = new List<CanvasDiagnosticItem>();
        public List<string> PluginsUsed { get; } = new List<string>();
    }

    /// <summary>
    /// Conjunto de utilitários práticos para produtividade no Canvas do Grasshopper:
    /// grupos coloridos prontos, alinhamento/distribuição com Undo, controle em lote de fios,
    /// temas rápidos do canvas, navegação por erros/avisos e auditoria de gargalos.
    /// </summary>
    public static class CanvasUtilities
    {
        public static readonly (string Name, Color Color)[] GroupPresets =
        {
            ("Entradas / Parâmetros", Color.FromArgb(145, 59, 130, 246)),
            ("Processamento / Geometria", Color.FromArgb(145, 139, 92, 246)),
            ("Análise / Acústica", Color.FromArgb(145, 245, 158, 11)),
            ("Saídas / Resultados", Color.FromArgb(145, 16, 185, 129)),
            ("Documentação / Notas", Color.FromArgb(135, 100, 116, 139))
        };

        private static bool _savedDefaultSkin;
        private static bool _defMono;
        private static Color _defMonoColor, _defBack, _defGrid, _defEdge, _defShade, _defWireDefault;
        private static int _lastIssueIndex = -1;

        public static CanvasVisualTheme CurrentTheme { get; private set; } = CanvasVisualTheme.DefaultGH;

        /// <summary>Cria um grupo estilizado envolvendo os objetos selecionados (com Undo).</summary>
        public static string GroupSelectionWithPreset(GH_Document doc, string title, Color color)
        {
            if (doc == null) return "Nenhum documento aberto.";
            var selected = doc.SelectedObjects().Where(o => !(o is GH_Group)).ToList();
            if (selected.Count == 0) return "Selecione ao menos um componente para agrupar.";

            var grp = new GH_Group
            {
                NickName = title,
                Colour = color,
                Border = GH_GroupBorder.Blob
            };
            grp.CreateAttributes();
            foreach (IGH_DocumentObject obj in selected)
                grp.AddObject(obj.InstanceGuid);

            doc.UndoUtil.RecordAddObjectEvent($"Glaux: Agrupar ({title})", grp);
            doc.AddObject(grp, false);
            grp.ExpireCaches();
            Instances.ActiveCanvas?.Refresh();
            return $"Grupo '{title}' criado com {selected.Count} objeto(s).";
        }

        /// <summary>Alinha ou distribui os objetos selecionados no canvas preservando Undo.</summary>
        public static string AlignOrDistributeSelection(GH_Document doc, CanvasAlignMode mode)
        {
            if (doc == null) return "Nenhum documento aberto.";
            var objs = doc.SelectedObjects()
                .Where(o => o?.Attributes != null && !(o is GH_Group))
                .ToList();

            int minRequired = (mode == CanvasAlignMode.DistributeVertical || mode == CanvasAlignMode.DistributeHorizontal) ? 3 : 2;
            if (objs.Count < minRequired)
                return $"Selecione pelo menos {minRequired} objetos para esta operação.";

            doc.UndoUtil.RecordLayoutEvent($"Glaux: {mode}", objs);

            switch (mode)
            {
                case CanvasAlignMode.Left:
                {
                    float targetX = objs.Min(o => o.Attributes.Bounds.Left);
                    foreach (var o in objs)
                        MoveBy(o, targetX - o.Attributes.Bounds.Left, 0f);
                    break;
                }
                case CanvasAlignMode.Right:
                {
                    float targetRight = objs.Max(o => o.Attributes.Bounds.Right);
                    foreach (var o in objs)
                        MoveBy(o, targetRight - o.Attributes.Bounds.Right, 0f);
                    break;
                }
                case CanvasAlignMode.Top:
                {
                    float targetY = objs.Min(o => o.Attributes.Bounds.Top);
                    foreach (var o in objs)
                        MoveBy(o, 0f, targetY - o.Attributes.Bounds.Top);
                    break;
                }
                case CanvasAlignMode.Bottom:
                {
                    float targetBottom = objs.Max(o => o.Attributes.Bounds.Bottom);
                    foreach (var o in objs)
                        MoveBy(o, 0f, targetBottom - o.Attributes.Bounds.Bottom);
                    break;
                }
                case CanvasAlignMode.DistributeVertical:
                {
                    var ordered = objs.OrderBy(o => o.Attributes.Bounds.Top).ToList();
                    float topMost = ordered.First().Attributes.Bounds.Top;
                    float bottomMost = ordered.Last().Attributes.Bounds.Bottom;
                    float sumHeights = ordered.Sum(o => o.Attributes.Bounds.Height);
                    float gap = (bottomMost - topMost - sumHeights) / Math.Max(1, ordered.Count - 1);
                    float cursor = topMost;
                    foreach (var o in ordered)
                    {
                        MoveBy(o, 0f, cursor - o.Attributes.Bounds.Top);
                        cursor += o.Attributes.Bounds.Height + gap;
                    }
                    break;
                }
                case CanvasAlignMode.DistributeHorizontal:
                {
                    var ordered = objs.OrderBy(o => o.Attributes.Bounds.Left).ToList();
                    float leftMost = ordered.First().Attributes.Bounds.Left;
                    float rightMost = ordered.Last().Attributes.Bounds.Right;
                    float sumWidths = ordered.Sum(o => o.Attributes.Bounds.Width);
                    float gap = (rightMost - leftMost - sumWidths) / Math.Max(1, ordered.Count - 1);
                    float cursor = leftMost;
                    foreach (var o in ordered)
                    {
                        MoveBy(o, cursor - o.Attributes.Bounds.Left, 0f);
                        cursor += o.Attributes.Bounds.Width + gap;
                    }
                    break;
                }
                case CanvasAlignMode.StackVerticalCompact:
                {
                    var ordered = objs.OrderBy(o => o.Attributes.Bounds.Top).ToList();
                    float leftX = ordered.Min(o => o.Attributes.Bounds.Left);
                    float cursor = ordered.First().Attributes.Bounds.Top;
                    const float gap = 12f;
                    foreach (var o in ordered)
                    {
                        MoveBy(o, leftX - o.Attributes.Bounds.Left, cursor - o.Attributes.Bounds.Top);
                        cursor += o.Attributes.Bounds.Height + gap;
                    }
                    break;
                }
            }

            foreach (GH_Group grp in doc.Objects.OfType<GH_Group>())
                grp.ExpireCaches();

            Instances.ActiveCanvas?.Refresh();
            return $"{objs.Count} objetos reorganizados.";
        }

        private static void MoveBy(IGH_DocumentObject obj, float dx, float dy)
        {
            if (Math.Abs(dx) < 0.01f && Math.Abs(dy) < 0.01f) return;
            PointF p = obj.Attributes.Pivot;
            obj.Attributes.Pivot = new PointF(p.X + dx, p.Y + dy);
            obj.Attributes.ExpireLayout();
        }

        /// <summary>Altera o estilo de exibição dos fios de entrada da seleção (com Undo).</summary>
        public static string SetSelectionWireDisplay(GH_Document doc, GH_ParamWireDisplay display)
        {
            if (doc == null) return "Nenhum documento aberto.";
            var targets = new List<IGH_Param>();
            foreach (IGH_DocumentObject obj in doc.SelectedObjects())
            {
                if (obj is IGH_Param p)
                    targets.Add(p);
                else if (obj is IGH_Component comp)
                    targets.AddRange(comp.Params.Input);
            }

            if (targets.Count == 0)
                return "Selecione componentes ou parâmetros para alterar o estilo dos fios.";

            doc.UndoUtil.RecordWireEvent($"Glaux: Fios ({display})", targets);
            foreach (IGH_Param p in targets)
                p.WireDisplay = display;

            Instances.ActiveCanvas?.Refresh();
            return $"Estilo de fios '{display}' aplicado em {targets.Count} entrada(s).";
        }

        /// <summary>Aplica um tema visual instantâneo e reversível no Canvas do Grasshopper.</summary>
        public static void ApplyCanvasTheme(CanvasVisualTheme theme)
        {
            if (!_savedDefaultSkin)
            {
                _savedDefaultSkin = true;
                _defMono = GH_Skin.canvas_mono;
                _defMonoColor = GH_Skin.canvas_mono_color;
                _defBack = GH_Skin.canvas_back;
                _defGrid = GH_Skin.canvas_grid;
                _defEdge = GH_Skin.canvas_edge;
                _defShade = GH_Skin.canvas_shade;
                _defWireDefault = GH_Skin.wire_default;
            }

            switch (theme)
            {
                case CanvasVisualTheme.CleanPresentation:
                    GH_Skin.canvas_mono = true;
                    GH_Skin.canvas_mono_color = Color.FromArgb(248, 250, 252);
                    GH_Skin.canvas_back = Color.FromArgb(248, 250, 252);
                    GH_Skin.canvas_grid = Color.Transparent;
                    GH_Skin.canvas_edge = Color.FromArgb(226, 232, 240);
                    GH_Skin.canvas_shade = Color.Transparent;
                    GH_Skin.wire_default = Color.FromArgb(140, 51, 65, 85);
                    break;

                case CanvasVisualTheme.DarkStudio:
                    GH_Skin.canvas_mono = false;
                    GH_Skin.canvas_back = Color.FromArgb(28, 33, 42);
                    GH_Skin.canvas_grid = Color.FromArgb(40, 255, 255, 255);
                    GH_Skin.canvas_edge = Color.FromArgb(70, 148, 163, 184);
                    GH_Skin.canvas_shade = Color.FromArgb(65, 0, 0, 0);
                    GH_Skin.wire_default = Color.FromArgb(190, 203, 213, 225);
                    break;

                default:
                    GH_Skin.canvas_mono = _defMono;
                    GH_Skin.canvas_mono_color = _defMonoColor;
                    GH_Skin.canvas_back = _defBack;
                    GH_Skin.canvas_grid = _defGrid;
                    GH_Skin.canvas_edge = _defEdge;
                    GH_Skin.canvas_shade = _defShade;
                    GH_Skin.wire_default = _defWireDefault;
                    break;
            }

            CurrentTheme = theme;
            Instances.ActiveCanvas?.Refresh();
        }

        /// <summary>Desliga o preview 3D no Rhino de todos os objetos, preservando os selecionados.</summary>
        public static string DisableAllPreviewsExceptSelection(GH_Document doc)
        {
            if (doc == null) return "Nenhum documento aberto.";
            var keep = new HashSet<Guid>(doc.SelectedObjects().Select(o => o.InstanceGuid));
            int hiddenCount = 0;

            foreach (IGH_DocumentObject obj in doc.Objects)
            {
                if (keep.Contains(obj.InstanceGuid)) continue;
                if (obj is IGH_PreviewObject prev && !prev.Hidden && prev.IsPreviewCapable)
                {
                    if (obj is IGH_ActiveObject active)
                        doc.UndoUtil.RecordPreviewEvent("Glaux: Ocultar Previews", active);
                    prev.Hidden = true;
                    hiddenCount++;
                }
            }

            Instances.ActiveCanvas?.Refresh();
            Rhino.RhinoDoc.ActiveDoc?.Views.Redraw();
            return hiddenCount == 0
                ? "Nenhum preview extra estava ligado."
                : $"{hiddenCount} preview(s) desligado(s) (seleção mantida).";
        }

        /// <summary>Seleciona componentes/parâmetros totalmente soltos (sem conexões de entrada nem saída).</summary>
        public static string SelectDisconnectedOrphans(GH_Document doc)
        {
            if (doc == null) return "Nenhum documento aberto.";
            doc.DeselectAll();
            int count = 0;

            foreach (IGH_DocumentObject obj in doc.Objects)
            {
                if (obj is GH_Group || obj is GH_Scribble || obj is GH_Markup) continue;
                bool connected = false;

                if (obj is IGH_Component comp)
                {
                    connected = comp.Params.Input.Any(p => p.SourceCount > 0) ||
                                comp.Params.Output.Any(p => p.Recipients.Count > 0);
                }
                else if (obj is IGH_Param param)
                {
                    connected = param.SourceCount > 0 || param.Recipients.Count > 0;
                }
                else
                {
                    connected = true;
                }

                if (!connected && obj.Attributes != null)
                {
                    obj.Attributes.Selected = true;
                    count++;
                }
            }

            Instances.ActiveCanvas?.Refresh();
            return count == 0
                ? "Nenhum objeto solto encontrado no canvas."
                : $"{count} objeto(s) solto(s) selecionado(s).";
        }

        /// <summary>Navega com zoom suave até o próximo componente com erro ou aviso.</summary>
        public static string NavigateToNextIssue(GH_Canvas canvas)
        {
            if (canvas?.Document == null) return "Nenhum documento aberto.";
            var issues = canvas.Document.Objects
                .OfType<IGH_ActiveObject>()
                .Where(o => o.RuntimeMessageLevel == GH_RuntimeMessageLevel.Error ||
                            o.RuntimeMessageLevel == GH_RuntimeMessageLevel.Warning)
                .OrderByDescending(o => o.RuntimeMessageLevel == GH_RuntimeMessageLevel.Error)
                .ThenBy(o => o.Attributes?.Pivot.X ?? 0f)
                .ToList();

            if (issues.Count == 0)
                return "Nenhum erro ou aviso no documento atual!";

            _lastIssueIndex = (_lastIssueIndex + 1) % issues.Count;
            IGH_ActiveObject target = issues[_lastIssueIndex];
            FocusObject(canvas, target);

            string tipo = target.RuntimeMessageLevel == GH_RuntimeMessageLevel.Error ? "ERRO" : "AVISO";
            return $"[{_lastIssueIndex + 1}/{issues.Count}] {tipo}: {target.Name}";
        }

        /// <summary>Centraliza e dá zoom suave no objeto informado no Canvas.</summary>
        public static void FocusObject(GH_Canvas canvas, IGH_DocumentObject obj)
        {
            if (canvas == null || obj?.Attributes == null) return;
            canvas.Document?.DeselectAll();
            obj.Attributes.Selected = true;

            RectangleF bb = obj.Attributes.Bounds;
            var center = new PointF(bb.X + bb.Width * 0.5f, bb.Y + bb.Height * 0.5f);
            float zoom = Math.Max(1.0f, Math.Min(1.6f, canvas.Viewport.Zoom));
            var nv = new GH_NamedView("GlauxFocus", center, zoom, GH_NamedViewType.center);
            nv.SetToViewport(canvas, 220);
            canvas.Refresh();
        }

        /// <summary>Coleta relatório completo de erros, avisos, tempos de execução e plugins usados.</summary>
        public static CanvasDiagnosticsReport CollectDiagnostics(GH_Document doc)
        {
            var report = new CanvasDiagnosticsReport();
            if (doc == null) return report;

            var pluginSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeList = new List<(IGH_ActiveObject Obj, double Ms)>();

            foreach (IGH_DocumentObject obj in doc.Objects)
            {
                report.TotalObjects++;
                if (obj is GH_Group) { report.TotalGroups++; continue; }

                if (obj is IGH_Component comp)
                {
                    report.TotalComponents++;
                    report.TotalWires += comp.Params.Input.Sum(p => p.SourceCount);
                }
                else if (obj is IGH_Param param)
                {
                    report.TotalWires += param.SourceCount;
                }

                try
                {
                    GH_AssemblyInfo asm = Instances.ComponentServer.FindAssemblyByObject(obj);
                    if (asm != null && !asm.IsCoreLibrary && !string.IsNullOrWhiteSpace(asm.Name))
                        pluginSet.Add($"{asm.Name} ({asm.Version})");
                }
                catch { }

                if (obj is IGH_ActiveObject active)
                {
                    double ms = active.ProcessorTime.TotalMilliseconds;
                    report.TotalTimeMs += ms;
                    activeList.Add((active, ms));

                    if (active.RuntimeMessageLevel == GH_RuntimeMessageLevel.Error ||
                        active.RuntimeMessageLevel == GH_RuntimeMessageLevel.Warning)
                    {
                        var msgs = new List<string>();
                        if (active.RuntimeMessageLevel == GH_RuntimeMessageLevel.Error)
                            msgs.AddRange(active.RuntimeMessages(GH_RuntimeMessageLevel.Error));
                        msgs.AddRange(active.RuntimeMessages(GH_RuntimeMessageLevel.Warning));

                        report.Issues.Add(new CanvasDiagnosticItem
                        {
                            InstanceGuid = active.InstanceGuid,
                            Name = string.IsNullOrWhiteSpace(active.NickName) || active.NickName == active.Name
                                ? active.Name
                                : $"{active.Name} ({active.NickName})",
                            Category = active.Category,
                            Level = active.RuntimeMessageLevel == GH_RuntimeMessageLevel.Error ? "ERRO" : "AVISO",
                            Message = string.Join(" | ", msgs.Where(m => !string.IsNullOrWhiteSpace(m))),
                            Milliseconds = ms
                        });
                    }
                }
            }

            report.Issues.Sort((a, b) =>
            {
                int cmp = string.CompareOrdinal(b.Level, a.Level); // ERRO antes de AVISO
                return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            double denom = Math.Max(0.001, report.TotalTimeMs);
            foreach (var (obj, ms) in activeList.Where(x => x.Ms > 0.05).OrderByDescending(x => x.Ms).Take(15))
            {
                report.Slowest.Add(new CanvasDiagnosticItem
                {
                    InstanceGuid = obj.InstanceGuid,
                    Name = obj.Name,
                    Category = obj.Category,
                    Level = obj.RuntimeMessageLevel.ToString(),
                    Milliseconds = ms,
                    PercentOfTotal = 100.0 * ms / denom
                });
            }

            report.PluginsUsed.AddRange(pluginSet);
            return report;
        }
    }
}
