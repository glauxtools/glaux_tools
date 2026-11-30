using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using GH_IO.Serialization;
using Grasshopper.GUI;
using Grasshopper.GUI.Canvas;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Attributes;
using Grasshopper.Kernel.Types;
using Rhino;
using Rhino.Display;
using Rhino.Geometry;

namespace Buraqueira_Tools
{
    public enum PillViewLayerOverride
    {
        Auto = 0,
        ForceShow = 1,
        ForceHide = 2
    }

    /// <summary>
    /// Pilha "Pill View Layer": vincula geometrias (e opcionalmente cor, espessura de linha e Display Mode)
    /// a uma ou mais vistas específicas. Integra diretamente com o Pill View Generator (Active Name) e o
    /// Pill Viewport 3D Capture (Display Mode), ou filtra automaticamente por viewport do Rhino quando
    /// 'Active View' não está conectado.
    /// </summary>
    public class PillViewLayer_Component : GH_Component
    {
        public PillViewLayerOverride VisibilityOverride = PillViewLayerOverride.Auto;
        public bool ApplyDisplayModeToViewport = true;
        public bool DrawWiresOnSurfaces = true;

        // Estado em cache para renderização no Viewport e no painel do Canvas
        private readonly List<Mesh> _drawMeshes = new List<Mesh>();
        private readonly List<Brep> _drawBreps = new List<Brep>();
        private readonly List<Curve> _drawCurves = new List<Curve>();
        private readonly List<Point3d> _drawPoints = new List<Point3d>();
        private readonly List<string> _targetRules = new List<string>();
        private BoundingBox _clipBox = BoundingBox.Empty;
        private DisplayMaterial _fillMaterial;
        private Color _wireColor = Color.FromArgb(220, 30, 41, 59);
        private int _wireWidth = 2;
        private double _opacity = 1.0;

        public bool HasExplicitActiveView { get; private set; }
        public bool IsCurrentlyVisible { get; private set; }
        public string LastActiveView { get; private set; } = "";
        public string LastTargetSummary { get; private set; } = "All";
        public string LastMatchedRule { get; private set; } = "";
        public string LastDisplayMode { get; private set; } = "";
        public int CachedGeometryCount { get; private set; }
        public Color PreviewAccentColor { get; private set; } = Color.FromArgb(14, 165, 233);

        public PillViewLayer_Component()
            : base(
                "Pill View Layer",
                "PillViewLayer",
                "Controla visibilidade, estilo de preview e Display Mode de geometrias por vista.\n" +
                "• Conecte a saída 'Active Name (AName)' do Pill View Generator em 'Active View' para mostrar geometrias e modos específicos em cada vista (ex.: raios laterais só na Planta, espelhos de teto só no Corte, volume 3D na Isométrica).\n" +
                "• Se 'Active View' não for conectado, filtra automaticamente pelo nome de cada Viewport aberto no Rhino (Top, Right, Front, Perspective).\n" +
                "• Aceita múltiplas vistas ('Top, Isometric NE'), grupos ('Isometric', 'Orthogonal', 'All') e exclusão ('!Top').",
                "Glaux Tools",
                "Visual")
        {
        }

        public override Guid ComponentGuid => new Guid("b7110016-e1ef-4000-8000-000000000016");

        protected override Bitmap Icon => GlauxToolsIcons.PillViewLayer;

        public override GH_Exposure Exposure => GH_Exposure.primary;

        public override void CreateAttributes()
        {
            m_attributes = new PillViewLayer_Attributes(this);
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddGenericParameter(
                "Geometry", "Geo",
                "Geometria(s) a exibir nas vistas alvo (Brep, Mesh, Surface, Curve, Line, Polyline, Point, Box, SubD, etc.).",
                GH_ParamAccess.list);

            pManager.AddTextParameter(
                "Target Views", "Views",
                "Nome(s) da(s) vista(s) em que esta geometria deve aparecer.\n" +
                "Aceita nomes simples ('Top', 'Right', 'Isometric NE', 'Planta', 'Corte_AA'), lista ou separados por vírgula ('Top, Isometric NE'), grupos ('All', 'Isometric', 'Orthogonal') e exclusão com '!' (ex.: '!Top' aparece em todas exceto Top).",
                GH_ParamAccess.list);

            pManager.AddTextParameter(
                "Active View", "Act",
                "Nome da vista ativa atual — conecte diretamente 'Active Name (AName)' (ou 'Active Title') do Pill View Generator.\n" +
                "Se deixado desconectado, filtra automaticamente por cada Viewport aberto no Rhino (args.Viewport.Name).",
                GH_ParamAccess.item);

            pManager.AddTextParameter(
                "Display Mode", "Mode",
                "Modo de exibição do Rhino desejado para esta vista (ex.: 'Shaded', 'Ghosted', 'Arctic', 'Technical', 'Pen', 'Wireframe', 'Rendered', 'Monochrome').\n" +
                "Emitido na saída 'Mode' (pronto para conectar no Pill Viewport 3D Capture) e opcionalmente aplicado ao viewport ativo.",
                GH_ParamAccess.item);

            pManager.AddColourParameter(
                "Fill Color", "Col",
                "Cor de preenchimento/material das superfícies, Breps e malhas (ou cor principal de curvas/pontos quando Wire Color estiver vazio).",
                GH_ParamAccess.item);

            pManager.AddColourParameter(
                "Wire Color", "WCol",
                "Cor de linhas, curvas, arestas e pontos. Se omitido, usa automaticamente um tom derivado de Fill Color.",
                GH_ParamAccess.item);

            pManager.AddIntegerParameter(
                "Wire Width", "W",
                "Espessura de curvas, linhas e arestas em pixels (1 a 12). Padrão: 2.",
                GH_ParamAccess.item,
                2);

            pManager.AddNumberParameter(
                "Opacity", "Op",
                "Opacidade do preenchimento (0.0 = somente aramado/transparente, 1.0 = sólido opaco). Padrão: 0.85.",
                GH_ParamAccess.item,
                0.85);

            pManager.AddBooleanParameter(
                "Enabled", "On",
                "Liga/desliga rapidamente esta camada de vista (False oculta a geometria em todas as vistas). Padrão: True.",
                GH_ParamAccess.item,
                true);

            for (int i = 0; i < pManager.ParamCount; i++)
                pManager[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddGenericParameter(
                "Geometry", "Geo",
                "Geometrias filtradas: repassadas somente quando a camada está visível na vista ativa (lista vazia quando oculta).",
                GH_ParamAccess.list);

            pManager.AddBooleanParameter(
                "Visible", "Vis",
                "True quando esta camada está ativa/visível para a vista atual; False quando oculta.",
                GH_ParamAccess.item);

            pManager.AddTextParameter(
                "Display Mode", "Mode",
                "Modo de exibição ativo quando a camada está visível (vazio quando oculta). Conecte à entrada 'Display Mode' do Pill Viewport 3D Capture.",
                GH_ParamAccess.item);

            pManager.AddTextParameter(
                "Status", "Info",
                "Resumo legível do estado de visibilidade, regra casada, quantidade de geometrias e Display Mode.",
                GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            _drawMeshes.Clear();
            _drawBreps.Clear();
            _drawCurves.Clear();
            _drawPoints.Clear();
            _targetRules.Clear();
            _clipBox = BoundingBox.Empty;

            var rawGeos = new List<IGH_Goo>();
            DA.GetDataList(0, rawGeos);

            var inViews = new List<string>();
            DA.GetDataList(1, inViews);
            foreach (var v in inViews)
                if (!string.IsNullOrWhiteSpace(v)) _targetRules.Add(v.Trim());

            string activeView = "";
            bool hasAct = DA.GetData(2, ref activeView) && !string.IsNullOrWhiteSpace(activeView);
            HasExplicitActiveView = hasAct;
            LastActiveView = hasAct ? activeView.Trim() : "(por Viewport)";

            string displayMode = "";
            DA.GetData(3, ref displayMode);
            displayMode = (displayMode ?? "").Trim();

            Color fillColor = Color.FromArgb(255, 148, 163, 184);
            bool hasFillCol = DA.GetData(4, ref fillColor);

            Color wireColor = Color.Empty;
            bool hasWireCol = DA.GetData(5, ref wireColor);

            int wireWidth = 2;
            DA.GetData(6, ref wireWidth);
            _wireWidth = Math.Max(1, Math.Min(12, wireWidth));

            double opacity = 0.85;
            DA.GetData(7, ref opacity);
            _opacity = Math.Max(0.0, Math.Min(1.0, opacity));

            bool enabled = true;
            DA.GetData(8, ref enabled);

            if (!hasWireCol)
            {
                if (hasFillCol)
                    _wireColor = Color.FromArgb(255, Math.Max(0, (int)(fillColor.R * 0.68)), Math.Max(0, (int)(fillColor.G * 0.68)), Math.Max(0, (int)(fillColor.B * 0.68)));
                else
                    _wireColor = Color.FromArgb(230, 30, 41, 59);
            }
            else
            {
                _wireColor = wireColor;
            }

            PreviewAccentColor = hasFillCol ? fillColor : (hasWireCol ? wireColor : Color.FromArgb(14, 165, 233));

            double effOpacity = _opacity * (fillColor.A / 255.0);
            _fillMaterial = new DisplayMaterial(Color.FromArgb(255, fillColor.R, fillColor.G, fillColor.B))
            {
                Transparency = Math.Max(0.0, Math.Min(1.0, 1.0 - effOpacity)),
                Shine = 0.25
            };

            // Resumo legível das vistas alvo
            LastTargetSummary = _targetRules.Count > 0 ? string.Join(", ", _targetRules) : "All";

            // Extrair geometrias para cache de desenho e BoundingBox
            var validGeos = new List<IGH_Goo>();
            foreach (var goo in rawGeos)
            {
                if (goo == null || !goo.IsValid) continue;
                validGeos.Add(goo);
                ExtractDrawable(goo);
            }
            CachedGeometryCount = validGeos.Count;

            // Avaliar visibilidade
            string matchedRule = "";
            bool visible;
            if (!enabled || VisibilityOverride == PillViewLayerOverride.ForceHide)
            {
                visible = false;
                matchedRule = !enabled ? "Desativado" : "Oculto manualmente";
            }
            else if (VisibilityOverride == PillViewLayerOverride.ForceShow)
            {
                visible = true;
                matchedRule = "Forçado visível";
            }
            else if (hasAct)
            {
                visible = PillViewLayerMatcher.Matches(activeView, _targetRules, out matchedRule);
            }
            else
            {
                // Sem Active View conectado: o filtro por viewport acontece dinamicamente em DrawViewport*.
                // Para saídas e Display Mode, verifica o Viewport ativo atual do Rhino.
                string vpName = RhinoDoc.ActiveDoc?.Views?.ActiveView?.ActiveViewport?.Name ?? "";
                visible = string.IsNullOrWhiteSpace(vpName)
                    ? (_targetRules.Count == 0)
                    : PillViewLayerMatcher.Matches(vpName, _targetRules, out matchedRule);
            }

            IsCurrentlyVisible = visible;
            LastMatchedRule = matchedRule;
            LastDisplayMode = visible ? displayMode : "";

            // Aplicar Display Mode ao viewport ativo do Rhino quando configurado e visível
            if (visible && ApplyDisplayModeToViewport && !string.IsNullOrWhiteSpace(displayMode))
            {
                ApplyRhinoDisplayMode(displayMode);
            }

            // Saídas filtradas
            if (visible)
                DA.SetDataList(0, validGeos);
            else
                DA.SetDataList(0, new List<IGH_Goo>());

            DA.SetData(1, visible);
            if (visible && !string.IsNullOrWhiteSpace(displayMode))
                DA.SetData(2, displayMode);

            string modeTag = !string.IsNullOrWhiteSpace(displayMode) ? $" · Modo: {displayMode}" : "";
            string status = visible
                ? $"VISÍVEL em '{LastActiveView}' (regra: {matchedRule}) · {validGeos.Count} obj{modeTag}"
                : $"OCULTO em '{LastActiveView}' (alvo: {LastTargetSummary}) · {validGeos.Count} obj";
            DA.SetData(3, status);

            this.Message = visible
                ? (string.IsNullOrWhiteSpace(displayMode) ? $"👁 {LastTargetSummary}" : $"👁 {LastTargetSummary} · {displayMode}")
                : $"⊘ {LastTargetSummary}";
        }

        private void ExtractDrawable(IGH_Goo goo)
        {
            object raw = goo;
            if (goo is GH_Brep gb && gb.Value != null) raw = gb.Value;
            else if (goo is GH_Mesh gm && gm.Value != null) raw = gm.Value;
            else if (goo is GH_Curve gc && gc.Value != null) raw = gc.Value;
            else if (goo is GH_Surface gs && gs.Value != null) raw = gs.Value;
            else if (goo is GH_Point gp && gp.Value.IsValid) raw = gp.Value;
            else if (goo is GH_Line gl && gl.Value.IsValid) raw = gl.Value;
            else if (goo is GH_Circle gcir && gcir.Value.IsValid) raw = gcir.Value;
            else if (goo is GH_Arc garc && garc.Value.IsValid) raw = garc.Value;
            else if (goo is GH_Rectangle grect && grect.Value.IsValid) raw = grect.Value;
            else if (goo is GH_Box gbox && gbox.Value.IsValid) raw = gbox.Value;
            else if (goo is GH_SubD gsub && gsub.Value != null) raw = gsub.Value;
            else raw = goo.ScriptVariable();

            if (raw is Mesh m && m.IsValid)
            {
                _drawMeshes.Add(m);
                _clipBox.Union(m.GetBoundingBox(false));
            }
            else if (raw is Brep b && b.IsValid)
            {
                _drawBreps.Add(b);
                _clipBox.Union(b.GetBoundingBox(false));
            }
            else if (raw is Surface s && s.IsValid)
            {
                Brep sb = s.ToBrep();
                if (sb != null && sb.IsValid)
                {
                    _drawBreps.Add(sb);
                    _clipBox.Union(sb.GetBoundingBox(false));
                }
            }
            else if (raw is SubD sd && sd.IsValid)
            {
                Mesh sm = Mesh.CreateFromSubD(sd, 2);
                if (sm != null && sm.IsValid)
                {
                    _drawMeshes.Add(sm);
                    _clipBox.Union(sm.GetBoundingBox(false));
                }
            }
            else if (raw is Curve c && c.IsValid)
            {
                _drawCurves.Add(c);
                _clipBox.Union(c.GetBoundingBox(false));
            }
            else if (raw is Line ln && ln.IsValid)
            {
                var lc = new LineCurve(ln);
                _drawCurves.Add(lc);
                _clipBox.Union(lc.GetBoundingBox(false));
            }
            else if (raw is Polyline pl && pl.IsValid && pl.Count >= 2)
            {
                var plc = new PolylineCurve(pl);
                _drawCurves.Add(plc);
                _clipBox.Union(plc.GetBoundingBox(false));
            }
            else if (raw is Circle cir && cir.IsValid)
            {
                var nc = cir.ToNurbsCurve();
                if (nc != null) { _drawCurves.Add(nc); _clipBox.Union(nc.GetBoundingBox(false)); }
            }
            else if (raw is Arc arc && arc.IsValid)
            {
                var nc = arc.ToNurbsCurve();
                if (nc != null) { _drawCurves.Add(nc); _clipBox.Union(nc.GetBoundingBox(false)); }
            }
            else if (raw is Rectangle3d rect && rect.IsValid)
            {
                var rc = rect.ToNurbsCurve();
                if (rc != null) { _drawCurves.Add(rc); _clipBox.Union(rc.GetBoundingBox(false)); }
            }
            else if (raw is Box bx && bx.IsValid)
            {
                var bb = bx.ToBrep();
                if (bb != null && bb.IsValid) { _drawBreps.Add(bb); _clipBox.Union(bb.GetBoundingBox(false)); }
            }
            else if (raw is Point3d pt && pt.IsValid)
            {
                _drawPoints.Add(pt);
                _clipBox.Union(pt);
            }
        }

        private static void ApplyRhinoDisplayMode(string modeName)
        {
            if (string.IsNullOrWhiteSpace(modeName)) return;
            string norm = PillViewLayerMatcher.Normalize(modeName);
            if (norm == "keep" || norm == "active" || norm == "atual" || norm == "manter") return;

            var view = RhinoDoc.ActiveDoc?.Views?.ActiveView;
            if (view == null || view.ActiveViewport == null) return;

            DisplayModeDescription found = ResolveDisplayMode(modeName);
            if (found != null && view.ActiveViewport.DisplayMode?.Id != found.Id)
            {
                view.ActiveViewport.DisplayMode = found;
                view.Redraw();
            }
        }

        private static DisplayModeDescription ResolveDisplayMode(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var direct = DisplayModeDescription.FindByName(name.Trim());
            if (direct != null) return direct;

            string norm = PillViewLayerMatcher.Normalize(name);
            string alias = norm switch
            {
                "aramado" => "wireframe",
                "sombreado" => "shaded",
                "renderizado" => "rendered",
                "fantasma" => "ghosted",
                "artico" => "arctic",
                "tecnico" => "technical",
                "artistico" => "artistic",
                "caneta" => "pen",
                "monocromatico" => "monochrome",
                "raiox" or "raio x" => "x-ray",
                "tracado de raios" => "raytraced",
                _ => norm
            };

            var modes = DisplayModeDescription.GetDisplayModes();
            if (modes == null) return null;
            foreach (var m in modes)
            {
                if (m == null) continue;
                string en = PillViewLayerMatcher.Normalize(m.EnglishName);
                string loc = PillViewLayerMatcher.Normalize(m.LocalName);
                if (en == alias || loc == alias || en == norm || loc == norm)
                    return m;
            }
            foreach (var m in modes)
            {
                if (m == null) continue;
                string en = PillViewLayerMatcher.Normalize(m.EnglishName);
                string loc = PillViewLayerMatcher.Normalize(m.LocalName);
                if (en.Contains(alias) || loc.Contains(alias))
                    return m;
            }
            return null;
        }

        private bool ShouldDrawInViewport(IGH_PreviewArgs args)
        {
            if (this.Hidden && !this.Locked) return false;
            if (VisibilityOverride == PillViewLayerOverride.ForceHide) return false;
            if (VisibilityOverride == PillViewLayerOverride.ForceShow) return true;
            if (HasExplicitActiveView) return IsCurrentlyVisible;

            // Sem Active View conectado -> decide dinamicamente pelo nome de CADA viewport do Rhino!
            string vpName = args?.Viewport?.Name ?? "";
            if (string.IsNullOrWhiteSpace(vpName)) return IsCurrentlyVisible;
            return PillViewLayerMatcher.Matches(vpName, _targetRules, out _);
        }

        public override BoundingBox ClippingBox => _clipBox.IsValid ? _clipBox : base.ClippingBox;

        public override void DrawViewportMeshes(IGH_PreviewArgs args)
        {
            if (!ShouldDrawInViewport(args) || _opacity <= 0.005) return;
            var mat = _fillMaterial ?? new DisplayMaterial(Color.FromArgb(180, 148, 163, 184));

            for (int i = 0; i < _drawMeshes.Count; i++)
            {
                var m = _drawMeshes[i];
                if (m == null) continue;
                if (m.VertexColors != null && m.VertexColors.Count == m.Vertices.Count && m.VertexColors.Count > 0)
                    args.Display.DrawMeshFalseColors(m);
                else
                    args.Display.DrawMeshShaded(m, mat);
            }
            for (int i = 0; i < _drawBreps.Count; i++)
            {
                var b = _drawBreps[i];
                if (b != null) args.Display.DrawBrepShaded(b, mat);
            }
        }

        public override void DrawViewportWires(IGH_PreviewArgs args)
        {
            if (!ShouldDrawInViewport(args)) return;

            if (DrawWiresOnSurfaces || _opacity <= 0.005)
            {
                for (int i = 0; i < _drawMeshes.Count; i++)
                    if (_drawMeshes[i] != null) args.Display.DrawMeshWires(_drawMeshes[i], _wireColor, Math.Max(1, _wireWidth - 1));
                for (int i = 0; i < _drawBreps.Count; i++)
                    if (_drawBreps[i] != null) args.Display.DrawBrepWires(_drawBreps[i], _wireColor, Math.Max(1, _wireWidth - 1));
            }
            for (int i = 0; i < _drawCurves.Count; i++)
                if (_drawCurves[i] != null) args.Display.DrawCurve(_drawCurves[i], _wireColor, _wireWidth);
            for (int i = 0; i < _drawPoints.Count; i++)
                args.Display.DrawPoint(_drawPoints[i], PointStyle.RoundSimple, Math.Max(3f, _wireWidth + 2f), _wireColor);
        }

        public void CycleOverride()
        {
            RecordUndoEvent("Alternar Visibilidade View Layer");
            VisibilityOverride = VisibilityOverride switch
            {
                PillViewLayerOverride.Auto => PillViewLayerOverride.ForceShow,
                PillViewLayerOverride.ForceShow => PillViewLayerOverride.ForceHide,
                _ => PillViewLayerOverride.Auto
            };
            ExpireSolution(true);
        }

        protected override void AppendAdditionalComponentMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalComponentMenuItems(menu);
            Menu_AppendSeparator(menu);

            Menu_AppendItem(menu, "Modo Automático (por Vista)", (s, e) =>
            {
                RecordUndoEvent("ViewLayer Auto");
                VisibilityOverride = PillViewLayerOverride.Auto;
                ExpireSolution(true);
            }, true, VisibilityOverride == PillViewLayerOverride.Auto);

            Menu_AppendItem(menu, "Forçar Visível (todas as vistas)", (s, e) =>
            {
                RecordUndoEvent("ViewLayer ForceShow");
                VisibilityOverride = PillViewLayerOverride.ForceShow;
                ExpireSolution(true);
            }, true, VisibilityOverride == PillViewLayerOverride.ForceShow);

            Menu_AppendItem(menu, "Forçar Oculto (mutar camada)", (s, e) =>
            {
                RecordUndoEvent("ViewLayer ForceHide");
                VisibilityOverride = PillViewLayerOverride.ForceHide;
                ExpireSolution(true);
            }, true, VisibilityOverride == PillViewLayerOverride.ForceHide);

            Menu_AppendSeparator(menu);

            Menu_AppendItem(menu, "Aplicar Display Mode ao Viewport automaticamente", (s, e) =>
            {
                RecordUndoEvent("Toggle ApplyDisplayMode");
                ApplyDisplayModeToViewport = !ApplyDisplayModeToViewport;
                ExpireSolution(true);
            }, true, ApplyDisplayModeToViewport);

            Menu_AppendItem(menu, "Exibir arestas/wires em Breps e Meshes", (s, e) =>
            {
                RecordUndoEvent("Toggle DrawWires");
                DrawWiresOnSurfaces = !DrawWiresOnSurfaces;
                ExpireSolution(true);
            }, true, DrawWiresOnSurfaces);
        }

        public override bool Write(GH_IWriter writer)
        {
            writer.SetInt32("VisibilityOverride", (int)VisibilityOverride);
            writer.SetBoolean("ApplyDisplayModeToViewport", ApplyDisplayModeToViewport);
            writer.SetBoolean("DrawWiresOnSurfaces", DrawWiresOnSurfaces);
            return base.Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            if (reader.ItemExists("VisibilityOverride"))
                VisibilityOverride = (PillViewLayerOverride)reader.GetInt32("VisibilityOverride");
            if (reader.ItemExists("ApplyDisplayModeToViewport"))
                ApplyDisplayModeToViewport = reader.GetBoolean("ApplyDisplayModeToViewport");
            if (reader.ItemExists("DrawWiresOnSurfaces"))
                DrawWiresOnSurfaces = reader.GetBoolean("DrawWiresOnSurfaces");
            return base.Read(reader);
        }
    }

    public class PillViewLayer_Attributes : GH_ComponentAttributes
    {
        private RectangleF m_btnToggleRect;

        public PillViewLayer_Attributes(PillViewLayer_Component owner) : base(owner) { }

        protected override void Layout()
        {
            base.Layout();
            const float footerH = 30f;
            float targetW = Math.Max(Bounds.Width, 210f);
            float dx = targetW - Bounds.Width;
            if (dx > 0f)
            {
                Bounds = new RectangleF(Bounds.X, Bounds.Y, targetW, Bounds.Height);
                m_innerBounds = new RectangleF(m_innerBounds.X, m_innerBounds.Y, m_innerBounds.Width + dx, m_innerBounds.Height);
                foreach (var outp in Owner.Params.Output)
                {
                    if (outp?.Attributes == null) continue;
                    var b = outp.Attributes.Bounds;
                    outp.Attributes.Bounds = new RectangleF(b.X + dx, b.Y, b.Width, b.Height);
                    outp.Attributes.Pivot = new PointF(outp.Attributes.Pivot.X + dx, outp.Attributes.Pivot.Y);
                }
            }

            RectangleF rec = Bounds;
            m_btnToggleRect = new RectangleF(rec.Left + 8f, rec.Bottom + 3f, rec.Width - 16f, footerH - 6f);
            Bounds = new RectangleF(rec.X, rec.Y, rec.Width, rec.Height + footerH);
        }

        protected override void Render(GH_Canvas canvas, Graphics graphics, GH_CanvasChannel channel)
        {
            base.Render(canvas, graphics, channel);
            if (channel != GH_CanvasChannel.Objects) return;
            var comp = Owner as PillViewLayer_Component;
            if (comp == null) return;

            bool vis = comp.IsCurrentlyVisible;
            Color bg = vis ? Color.FromArgb(235, 16, 130, 88) : Color.FromArgb(235, 71, 85, 105);
            if (comp.VisibilityOverride == PillViewLayerOverride.ForceShow) bg = Color.FromArgb(235, 14, 165, 233);
            else if (comp.VisibilityOverride == PillViewLayerOverride.ForceHide) bg = Color.FromArgb(235, 185, 28, 28);

            using (var path = RoundedRect(m_btnToggleRect, 5f))
            using (var br = new SolidBrush(bg))
            using (var pen = new Pen(Color.FromArgb(140, 255, 255, 255), 0.9f))
            {
                graphics.FillPath(br, path);
                graphics.DrawPath(pen, path);
            }

            // Bolinha de cor da camada
            var dotRect = new RectangleF(m_btnToggleRect.X + 6f, m_btnToggleRect.Y + (m_btnToggleRect.Height - 9f) * 0.5f, 9f, 9f);
            using (var dotBr = new SolidBrush(comp.PreviewAccentColor))
            using (var dotPen = new Pen(Color.White, 1.0f))
            {
                graphics.FillEllipse(dotBr, dotRect);
                graphics.DrawEllipse(dotPen, dotRect);
            }

            string prefix = comp.VisibilityOverride == PillViewLayerOverride.ForceShow ? "FORÇADO"
                : comp.VisibilityOverride == PillViewLayerOverride.ForceHide ? "MUTADO"
                : (vis ? "VISÍVEL" : "OCULTO");
            string targets = comp.LastTargetSummary;
            if (targets.Length > 14) targets = targets.Substring(0, 13) + "…";
            string lbl = $"{prefix} · {targets} ({comp.CachedGeometryCount})";

            var txtRect = new RectangleF(dotRect.Right + 4f, m_btnToggleRect.Y, m_btnToggleRect.Right - dotRect.Right - 8f, m_btnToggleRect.Height);
            using (var f = new Font("Segoe UI", 7.2f, FontStyle.Bold))
            using (var tBr = new SolidBrush(Color.White))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
            {
                graphics.DrawString(lbl, f, tBr, txtRect, sf);
            }
        }

        public override GH_ObjectResponse RespondToMouseDown(GH_Canvas sender, GH_CanvasMouseEvent e)
        {
            if (e.Button == MouseButtons.Left && m_btnToggleRect.Contains(e.CanvasLocation))
            {
                if (Owner is PillViewLayer_Component comp)
                {
                    comp.CycleOverride();
                    return GH_ObjectResponse.Handled;
                }
            }
            return base.RespondToMouseDown(sender, e);
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2f;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
