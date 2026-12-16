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
using Rhino.DocObjects;
using Rhino.Geometry;

namespace Buraqueira_Tools
{
    /// <summary>
    /// Matemática pura de resolução do plano de corte do Pill Clipping Plane (testável em net8.0 headless).
    /// </summary>
    public static class PillClippingPlaneMath
    {
        public static bool ResolvePlane(
            object rawCut,
            double offset,
            bool flip,
            out Plane resolvedPlane)
        {
            resolvedPlane = Plane.Unset;
            var defaultBbox = BoundingBox.Empty;
            var defaultFront = Vector3d.YAxis;
            var defaultCamDir = new Vector3d(0, 0, -1);

            Plane basePl;
            if (rawCut == null)
            {
                // Padrão: planta baixa horizontal em Z = 1.5 m mantendo o que está abaixo (-Z)
                basePl = new Plane
                {
                    Origin = new Point3d(0, 0, 1.5),
                    XAxis = Vector3d.XAxis,
                    YAxis = -Vector3d.YAxis,
                    ZAxis = -Vector3d.ZAxis
                };
            }
            else if (!PillViewCameraMath.TryParseCutPlane(rawCut, defaultBbox, defaultFront, defaultCamDir, out basePl))
            {
                return false;
            }

            if (Math.Abs(offset) > 1e-9)
            {
                Point3d movedOrigin = new Point3d(
                    basePl.Origin.X + basePl.ZAxis.X * offset,
                    basePl.Origin.Y + basePl.ZAxis.Y * offset,
                    basePl.Origin.Z + basePl.ZAxis.Z * offset);
                basePl = new Plane
                {
                    Origin = movedOrigin,
                    XAxis = basePl.XAxis,
                    YAxis = basePl.YAxis,
                    ZAxis = basePl.ZAxis
                };
            }

            if (flip)
            {
                basePl = new Plane
                {
                    Origin = basePl.Origin,
                    XAxis = basePl.XAxis,
                    YAxis = -basePl.YAxis,
                    ZAxis = -basePl.ZAxis
                };
            }

            resolvedPlane = basePl;
            return true;
        }
    }

    /// <summary>
    /// Pilha dedicada "Pill Clipping Plane" (PillClip): cria e controla um Clipping Plane gerenciado no Rhino
    /// em qualquer angulação (planta Z, corte lateral/frontal, linha ou Plane 3D inclinado), com deslocamento
    /// por slider (Offset), inversão de lado (Flip), seleção de viewports e saída Plane pronta para Pill Outline / Pill View Generator.
    /// </summary>
    public class PillClippingPlane_Component : GH_Component
    {
        private const string ManagedClipKey = "GlauxPillClipId";

        public bool QuickEnabled = true;
        public bool QuickFlip = false;
        public string QuickModeOverride = ""; // "", "Z=1.5", "X=0", "Y=0"

        public bool IsCurrentlyActive { get; private set; }
        public Plane ActivePlane { get; private set; } = Plane.Unset;
        public string ActiveViewportsSummary { get; private set; } = "Active";

        public PillClippingPlane_Component()
            : base(
                "Pill Clipping Plane",
                "PillClip",
                "Cria e controla um Clipping Plane gerenciado no Rhino em qualquer angulação (planta por altura Z, corte lateral/frontal, linha ou qualquer Plane 3D).\n" +
                "• Use 'Offset' com um Slider para varrer o corte em tempo real.\n" +
                "• Conecte a saída 'Cut Plane (Pl)' em 'Pill Outline (Cut)' para gerar pochê preto automático nas paredes cortadas, ou em 'Pill View Generator (Cut)'.",
                "Glaux Tools",
                "Visual")
        {
        }

        public override Guid ComponentGuid => new Guid("b7110019-e1ef-4000-8000-000000000019");

        protected override Bitmap Icon => GlauxToolsIcons.PillClippingPlane;

        public override GH_Exposure Exposure => GH_Exposure.primary;

        public override void CreateAttributes()
        {
            m_attributes = new PillClippingPlane_Attributes(this);
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddGenericParameter(
                "Plane / Z / Line", "Cut",
                "Definição do plano de corte: qualquer Plane 3D (horizontal, vertical ou inclinado), Line/Curve (corte vertical ao longo da linha), número Z (ex.: 1.5 para planta) ou texto ('Z=1.5', 'X=5', 'Y=3', 'Angle=45', 'none'). Padrão: planta em Z = 1.5.",
                GH_ParamAccess.item);

            pManager.AddNumberParameter(
                "Offset", "Off",
                "Deslocamento do corte ao longo da normal do plano (conecte um Slider para varrer o corte em tempo real). Padrão: 0.0.",
                GH_ParamAccess.item,
                0.0);

            pManager.AddBooleanParameter(
                "Flip", "Flip",
                "Inverte o lado cortado pelo Clipping Plane. Padrão: False.",
                GH_ParamAccess.item,
                false);

            pManager.AddTextParameter(
                "Target Viewports", "Vp",
                "Nome(s) do(s) viewport(s) onde o corte atua (ex.: 'Perspective', 'Top', 'All'). Se omitido, aplica no viewport ativo do Rhino.",
                GH_ParamAccess.list);

            pManager.AddNumberParameter(
                "Size", "Sz",
                "Tamanho visual do retângulo do Clipping Plane no Rhino. Padrão: 10.0.",
                GH_ParamAccess.item,
                10.0);

            pManager.AddBooleanParameter(
                "Enabled", "On",
                "Liga/desliga o Clipping Plane no Rhino (False remove o corte mantendo a pilha). Padrão: True.",
                GH_ParamAccess.item,
                true);

            for (int i = 0; i < pManager.ParamCount; i++)
                pManager[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddPlaneParameter(
                "Cut Plane", "Pl",
                "Plano de corte 3D ativo (ou Unset quando desligado). Conecte em 'Pill Outline (Cut)' ou 'Pill View Generator (Cut)'.",
                GH_ParamAccess.item);

            pManager.AddTextParameter(
                "Status", "Info",
                "Resumo do estado do Clipping Plane (origem, normal, viewports ativos).",
                GH_ParamAccess.item);

            if (pManager[0] is IGH_PreviewObject pCut) pCut.Hidden = true;
        }

        public bool ShowPreviewGuides { get; set; } = false;
        public bool ShowRhinoWidget { get; set; } = false;

        public override void DrawViewportWires(IGH_PreviewArgs args)
        {
            if (!ShowPreviewGuides) return;
            base.DrawViewportWires(args);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            object rawCut = null;
            bool hasCutInput = DA.GetData(0, ref rawCut) && rawCut != null;
            if (!hasCutInput && !string.IsNullOrWhiteSpace(QuickModeOverride))
                rawCut = QuickModeOverride;

            double offset = 0.0;
            DA.GetData(1, ref offset);

            bool inFlip = false;
            DA.GetData(2, ref inFlip);
            bool effectiveFlip = inFlip ^ QuickFlip;

            var vpNames = new List<string>();
            DA.GetDataList(3, vpNames);

            double size = 10.0;
            DA.GetData(4, ref size);
            size = Math.Max(0.5, size);

            bool inEnabled = true;
            DA.GetData(5, ref inEnabled);
            bool active = inEnabled && QuickEnabled;

            if (!active)
            {
                IsCurrentlyActive = false;
                ActivePlane = Plane.Unset;
                RemoveManagedClippingPlanes(RhinoDoc.ActiveDoc);
                DA.SetData(0, Plane.Unset);
                DA.SetData(1, "Clipping Plane desligado (OFF).");
                return;
            }

            if (!PillClippingPlaneMath.ResolvePlane(rawCut, offset, effectiveFlip, out Plane cutPlane))
            {
                IsCurrentlyActive = false;
                ActivePlane = Plane.Unset;
                RemoveManagedClippingPlanes(RhinoDoc.ActiveDoc);
                DA.SetData(0, Plane.Unset);
                DA.SetData(1, "Sem corte (entrada 'none' ou inválida).");
                return;
            }

            IsCurrentlyActive = true;
            ActivePlane = cutPlane;

            var doc = RhinoDoc.ActiveDoc;
            List<Guid> vpIds = ResolveTargetViewportIds(doc, vpNames, out string vpSummary);
            ActiveViewportsSummary = vpSummary;

            SyncManagedClippingPlane(doc, cutPlane, size, vpIds);

            DA.SetData(0, cutPlane);
            DA.SetData(1,
                $"ATIVO | Origem: ({cutPlane.Origin.X:F2}, {cutPlane.Origin.Y:F2}, {cutPlane.Origin.Z:F2}) | " +
                $"Normal (lado visível): ({cutPlane.ZAxis.X:F2}, {cutPlane.ZAxis.Y:F2}, {cutPlane.ZAxis.Z:F2}) | " +
                $"Viewports: {vpSummary}");
        }

        private static List<Guid> ResolveTargetViewportIds(RhinoDoc doc, List<string> vpNames, out string summary)
        {
            var ids = new List<Guid>();
            summary = "Active";
            if (doc?.Views == null) return ids;

            var cleanNames = (vpNames ?? new List<string>())
                .SelectMany(s => (s ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .ToList();

            if (cleanNames.Count == 0)
            {
                var active = doc.Views.ActiveView;
                if (active?.ActiveViewport != null)
                {
                    ids.Add(active.ActiveViewport.Id);
                    summary = active.ActiveViewport.Name;
                }
                return ids;
            }

            bool all = cleanNames.Any(n => n.Equals("all", StringComparison.OrdinalIgnoreCase) ||
                                           n.Equals("todos", StringComparison.OrdinalIgnoreCase) ||
                                           n == "*");
            if (all)
            {
                foreach (RhinoView v in doc.Views)
                    if (v?.ActiveViewport != null) ids.Add(v.ActiveViewport.Id);
                summary = $"All ({ids.Count})";
                return ids;
            }

            var matched = new List<string>();
            foreach (string name in cleanNames)
            {
                RhinoView v = doc.Views.Find(name, false);
                if (v?.ActiveViewport != null && !ids.Contains(v.ActiveViewport.Id))
                {
                    ids.Add(v.ActiveViewport.Id);
                    matched.Add(v.ActiveViewport.Name);
                }
            }

            if (ids.Count == 0 && doc.Views.ActiveView?.ActiveViewport != null)
            {
                ids.Add(doc.Views.ActiveView.ActiveViewport.Id);
                matched.Add(doc.Views.ActiveView.ActiveViewport.Name);
            }

            summary = matched.Count > 0 ? string.Join(", ", matched) : "Active";
            return ids;
        }

        private void SyncManagedClippingPlane(RhinoDoc doc, Plane cutPlane, double size, List<Guid> vpIds)
        {
            if (doc?.Objects == null) return;
            RemoveManagedClippingPlanes(doc);
            if (!cutPlane.IsValid || vpIds == null || vpIds.Count == 0) return;

            Plane widgetPlane = cutPlane;
            double widgetSize = size;
            if (!ShowRhinoWidget)
            {
                Vector3d xDir = cutPlane.XAxis;
                if (!xDir.Unitize()) xDir = Vector3d.XAxis;
                widgetPlane = new Plane(cutPlane.Origin + xDir * 5000.0, cutPlane.XAxis, cutPlane.YAxis);
                widgetSize = 0.05;
            }

            var attrs = new ObjectAttributes
            {
                Name = "Glaux_PillClip",
                ColorSource = ObjectColorSource.ColorFromObject,
                ObjectColor = Color.FromArgb(14, 165, 233)
            };
            attrs.SetUserString(ManagedClipKey, InstanceGuid.ToString());

            doc.Objects.AddClippingPlane(widgetPlane, widgetSize, widgetSize, vpIds, attrs);
            doc.Views?.Redraw();
        }

        private void RemoveManagedClippingPlanes(RhinoDoc doc)
        {
            if (doc?.Objects == null) return;
            string tag = InstanceGuid.ToString();
            var settings = new ObjectEnumeratorSettings
            {
                ObjectTypeFilter = ObjectType.ClipPlane,
                NormalObjects = true,
                LockedObjects = true,
                HiddenObjects = true,
                ReferenceObjects = false
            };
            var toDelete = new List<Guid>();
            foreach (RhinoObject obj in doc.Objects.GetObjectList(settings))
            {
                if (obj != null && !obj.IsDeleted && obj.Attributes?.GetUserString(ManagedClipKey) == tag)
                    toDelete.Add(obj.Id);
            }
            for (int i = 0; i < toDelete.Count; i++)
            {
                doc.Objects.Show(toDelete[i], ignoreLayerMode: true);
                doc.Objects.Unlock(toDelete[i], ignoreLayerMode: true);
                doc.Objects.Delete(toDelete[i], quiet: true);
            }
            if (toDelete.Count > 0) doc.Views?.Redraw();
        }

        public override void RemovedFromDocument(GH_Document document)
        {
            try { RemoveManagedClippingPlanes(RhinoDoc.ActiveDoc); } catch { }
            base.RemovedFromDocument(document);
        }

        public void ToggleEnabled()
        {
            RecordUndoEvent("Toggle PillClip Enabled");
            QuickEnabled = !QuickEnabled;
            ExpireSolution(true);
        }

        public void ToggleFlip()
        {
            RecordUndoEvent("Toggle PillClip Flip");
            QuickFlip = !QuickFlip;
            ExpireSolution(true);
        }

        protected override void AppendAdditionalComponentMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalComponentMenuItems(menu);
            Menu_AppendSeparator(menu);

            Menu_AppendItem(menu, "Ativo (ON)", (s, e) => ToggleEnabled(), true, QuickEnabled);
            Menu_AppendItem(menu, "Inverter lado cortado (Flip)", (s, e) => ToggleFlip(), true, QuickFlip);
            Menu_AppendItem(menu, "Exibir Plano Guia no Viewport", (s, e) =>
            {
                RecordUndoEvent("Toggle PillClip ShowPreviewGuides");
                ShowPreviewGuides = !ShowPreviewGuides;
                ExpirePreview(true);
            }, true, ShowPreviewGuides);
            Menu_AppendItem(menu, "Exibir Ícone do Clipping Plane no Rhino", (s, e) =>
            {
                RecordUndoEvent("Toggle PillClip ShowRhinoWidget");
                ShowRhinoWidget = !ShowRhinoWidget;
                ExpireSolution(true);
            }, true, ShowRhinoWidget);

            Menu_AppendSeparator(menu);
            Menu_AppendItem(menu, "Atalho (quando Cut não ligado): Planta Z=1.5", (s, e) =>
            {
                QuickModeOverride = "";
                ExpireSolution(true);
            }, true, string.IsNullOrEmpty(QuickModeOverride));
            Menu_AppendItem(menu, "Atalho (quando Cut não ligado): Corte Lateral X=0", (s, e) =>
            {
                QuickModeOverride = "X=0";
                ExpireSolution(true);
            }, true, QuickModeOverride == "X=0");
            Menu_AppendItem(menu, "Atalho (quando Cut não ligado): Corte Frontal Y=0", (s, e) =>
            {
                QuickModeOverride = "Y=0";
                ExpireSolution(true);
            }, true, QuickModeOverride == "Y=0");
        }

        public override bool Write(GH_IWriter writer)
        {
            writer.SetBoolean("QuickEnabled", QuickEnabled);
            writer.SetBoolean("QuickFlip", QuickFlip);
            writer.SetString("QuickModeOverride", QuickModeOverride ?? "");
            writer.SetBoolean("ShowPreviewGuides", ShowPreviewGuides);
            writer.SetBoolean("ShowRhinoWidget", ShowRhinoWidget);
            return base.Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            if (reader.ItemExists("QuickEnabled")) QuickEnabled = reader.GetBoolean("QuickEnabled");
            if (reader.ItemExists("QuickFlip")) QuickFlip = reader.GetBoolean("QuickFlip");
            if (reader.ItemExists("QuickModeOverride")) QuickModeOverride = reader.GetString("QuickModeOverride") ?? "";
            if (reader.ItemExists("ShowPreviewGuides")) ShowPreviewGuides = reader.GetBoolean("ShowPreviewGuides");
            if (reader.ItemExists("ShowRhinoWidget")) ShowRhinoWidget = reader.GetBoolean("ShowRhinoWidget");
            return base.Read(reader);
        }
    }

    public class PillClippingPlane_Attributes : GH_ComponentAttributes
    {
        private RectangleF m_btnToggleRect;
        private RectangleF m_btnFlipRect;

        public PillClippingPlane_Attributes(PillClippingPlane_Component owner) : base(owner) { }

        protected override void Layout()
        {
            base.Layout();
            const float footerH = 30f;
            float targetW = Math.Max(Bounds.Width, 196f);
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
            float innerW = rec.Width - 16f;
            float gap = 5f;
            float toggleW = innerW * 0.62f;
            float flipW = innerW - toggleW - gap;
            m_btnToggleRect = new RectangleF(rec.Left + 8f, rec.Bottom + 3f, toggleW, footerH - 6f);
            m_btnFlipRect = new RectangleF(m_btnToggleRect.Right + gap, rec.Bottom + 3f, flipW, footerH - 6f);
            Bounds = new RectangleF(rec.X, rec.Y, rec.Width, rec.Height + footerH);
        }

        protected override void Render(GH_Canvas canvas, Graphics graphics, GH_CanvasChannel channel)
        {
            base.Render(canvas, graphics, channel);
            if (channel != GH_CanvasChannel.Objects) return;
            if (!(Owner is PillClippingPlane_Component comp)) return;

            Color bgToggle = comp.IsCurrentlyActive
                ? Color.FromArgb(235, 14, 165, 233)
                : Color.FromArgb(225, 100, 116, 139);

            DrawPillButton(graphics, m_btnToggleRect, bgToggle,
                comp.IsCurrentlyActive ? $"CORTE ON · {Shorten(comp.ActiveViewportsSummary, 10)}" : "CORTE OFF");

            Color bgFlip = comp.QuickFlip
                ? Color.FromArgb(235, 245, 158, 11)
                : Color.FromArgb(235, 51, 65, 85);

            DrawPillButton(graphics, m_btnFlipRect, bgFlip, "⇄ FLIP");
        }

        private static void DrawPillButton(Graphics g, RectangleF rect, Color bg, string text)
        {
            using (var path = RoundedRect(rect, 5f))
            using (var br = new SolidBrush(bg))
            using (var pen = new Pen(Color.FromArgb(140, 255, 255, 255), 0.9f))
            {
                g.FillPath(br, path);
                g.DrawPath(pen, path);
            }
            using (var f = new System.Drawing.Font("Segoe UI", 7.0f, FontStyle.Bold))
            using (var tBr = new SolidBrush(Color.White))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
            {
                g.DrawString(text, f, tBr, rect, sf);
            }
        }

        private static string Shorten(string s, int max)
            => string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s.Substring(0, max - 1) + "…");

        public override GH_ObjectResponse RespondToMouseDown(GH_Canvas sender, GH_CanvasMouseEvent e)
        {
            if (e.Button == MouseButtons.Left && Owner is PillClippingPlane_Component comp)
            {
                if (m_btnToggleRect.Contains(e.CanvasLocation))
                {
                    comp.ToggleEnabled();
                    return GH_ObjectResponse.Handled;
                }
                if (m_btnFlipRect.Contains(e.CanvasLocation))
                {
                    comp.ToggleFlip();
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
