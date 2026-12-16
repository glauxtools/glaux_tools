using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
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
    public enum PillOutlinePreset
    {
        ArchitecturalDiagram = 0,
        ContoursOnly = 1,
        OuterSilhouetteOnly = 2,
        SoftContext = 3
    }

    /// <summary>
    /// Pilha "Pill Outline": extrai e renderiza em tempo real o contorno externo (silhueta) e as arestas internas
    /// visíveis de sólidos/Breps/Meshes com cores e espessuras independentes, reproduzindo o estilo de diagrama
    /// arquitetônico axonométrico/perspectivo (silhueta externa grossa + vincos internos finos + preenchimento opcional).
    /// </summary>
    public class PillOutline_Component : GH_Component
    {
        public bool LiveViewportSilhouette = true;
        public bool FlatDiagramShading = true;
        public bool AutoDetectRhinoClippingPlane = true;
        public PillOutlinePreset ActivePreset = PillOutlinePreset.ArchitecturalDiagram;
        public PillOutlineBoundaryMode BoundaryMode = PillOutlineBoundaryMode.GlobalOuter;

        private readonly List<PillOutlineMeshData> _meshes = new List<PillOutlineMeshData>();
        private readonly List<Curve> _passthroughCurves = new List<Curve>();
        private BoundingBox _clipBox = BoundingBox.Empty;

        // Estilo ativo (sincronizado em SolveInstance e exibido no footer do canvas)
        public Color OuterColor { get; private set; } = Color.FromArgb(15, 23, 42);
        public int OuterWidth { get; private set; } = 4;
        public Color InnerColor { get; private set; } = Color.FromArgb(100, 116, 139);
        public int InnerWidth { get; private set; } = 1;
        public Color FillColor { get; private set; } = Color.FromArgb(252, 252, 252);
        public double FillOpacity { get; private set; } = 1.0;
        public Color CutFillColor { get; private set; } = Color.FromArgb(15, 23, 42);
        public double CreaseAngleDeg { get; private set; } = 20.0;
        public bool IsEnabled { get; private set; } = true;
        public int CachedObjectCount { get; private set; }
        public int LastOuterEdgeCount { get; private set; }
        public int LastInnerEdgeCount { get; private set; }

        private bool _hasExplicitViewDir;
        private Vector3d _explicitTowardCamera = new Vector3d(1, -1, 1);
        private bool _hasExplicitCutPlane;
        private Plane _explicitCutPlane = Plane.Unset;
        private DisplayMaterial _fillMaterial;
        private DisplayMaterial _cutCapMaterial;

        // Cache por viewport para evitar recalcular arestas e pochê quando câmera e corte estão parados
        private sealed class ViewportEdgeCache
        {
            public string CameraKey;
            public string CutKey;
            public int GeometryVersion;
            public bool HasActiveCut;
            public List<Line> OuterLines = new List<Line>();
            public List<Line> InnerLines = new List<Line>();
            public List<Mesh> CapMeshes = new List<Mesh>();
            public List<Point3d[]> CapTriangles = new List<Point3d[]>();
            public List<Mesh> ClippedFillMeshes = new List<Mesh>();
            public List<Curve> CutBoundaryCurves = new List<Curve>();
        }

        private readonly Dictionary<Guid, ViewportEdgeCache> _vpCaches = new Dictionary<Guid, ViewportEdgeCache>();
        private int _geometryVersion;

        public PillOutline_Component()
            : base(
                "Pill Outline",
                "PillOutline",
                "Extrai e renderiza contornos de objetos separando Contorno Externo (silhueta) e Arestas Internas visíveis com cores e espessuras diferentes.\n" +
                "• Adapta automaticamente a silhueta em tempo real conforme você gira a câmera no Rhino (axonométrica ou perspectiva).\n" +
                "• Use Fill Opacity = 1.0 (branco) para diagramas arquitetônicos com silhueta forte, ou 0.0 para exibir somente os contornos.\n" +
                "• Emite as curvas separadas (Outer / Inner) prontas para PillPen, PillViewLayer ou Pill Vector Sheet Layout.",
                "Glaux Tools",
                "Visual")
        {
        }

        public override Guid ComponentGuid => new Guid("b7110018-e1ef-4000-8000-000000000018");

        protected override Bitmap Icon => GlauxToolsIcons.PillOutline;

        public override GH_Exposure Exposure => GH_Exposure.primary;

        public override void CreateAttributes()
        {
            m_attributes = new PillOutline_Attributes(this);
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddGenericParameter(
                "Geometry", "Geo",
                "Geometrias 3D (Brep, Mesh, Surface, Extrusion, Box, SubD) ou curvas para extração e estilização de contornos.",
                GH_ParamAccess.list);

            pManager.AddColourParameter(
                "Outer Color", "OCol",
                "Cor do contorno externo (silhueta e bordas externas). Padrão: Preto técnico (#0F172A).",
                GH_ParamAccess.item,
                Color.FromArgb(15, 23, 42));

            pManager.AddIntegerParameter(
                "Outer Width", "OW",
                "Espessura do contorno externo em pixels (0 = ocultar, 1 a 16). Padrão: 4.",
                GH_ParamAccess.item,
                4);

            pManager.AddColourParameter(
                "Inner Color", "ICol",
                "Cor das arestas/vincos internos visíveis. Padrão: Cinza ardósia (#64748B).",
                GH_ParamAccess.item,
                Color.FromArgb(100, 116, 139));

            pManager.AddIntegerParameter(
                "Inner Width", "IW",
                "Espessura das arestas internas em pixels (0 = ocultar internas, 1 a 12). Padrão: 1.",
                GH_ParamAccess.item,
                1);

            pManager.AddColourParameter(
                "Fill Color", "FCol",
                "Cor de preenchimento das faces do objeto. Padrão: Branco diagrama (#FCFCFC).",
                GH_ParamAccess.item,
                Color.FromArgb(252, 252, 252));

            pManager.AddNumberParameter(
                "Fill Opacity", "Op",
                "Opacidade do preenchimento (0.0 = apenas contornos sem preenchimento, 1.0 = sólido opaco). Padrão: 1.0.",
                GH_ParamAccess.item,
                1.0);

            pManager.AddNumberParameter(
                "Crease Angle", "Ang",
                "Ângulo diedro mínimo (em graus) para desenhar arestas internas (suaviza cilindros/curvas). Padrão: 20°.",
                GH_ParamAccess.item,
                20.0);

            pManager.AddGenericParameter(
                "View Direction", "Dir",
                "Direção de vista opcional (Vector3d ou Plane) para fixar o cálculo da silhueta. Se desconectado, acompanha automaticamente a câmera de cada viewport do Rhino.",
                GH_ParamAccess.item);

            pManager.AddBooleanParameter(
                "Enabled", "On",
                "Liga/desliga a renderização e extração de contornos. Padrão: True.",
                GH_ParamAccess.item,
                true);

            // Acrescentadas no final (índices 10 e 11) para preservar fios existentes
            pManager.AddGenericParameter(
                "Cut Plane", "Cut",
                "Plano de corte 3D opcional em qualquer angulação (Plane, Line/Curve para corte vertical ou número Z para planta).\nConecte 'Active Cut Plane (CutPl)' do Pill View Generator ou deixe desconectado para detectar automaticamente o Clipping Plane ativo do Rhino.",
                GH_ParamAccess.item);

            pManager.AddColourParameter(
                "Cut Fill Color", "CCol",
                "Cor de preenchimento sólido (pochê) no interior das paredes/sólidos cortados pelo plano de corte. Padrão: Preto técnico (#0F172A).",
                GH_ParamAccess.item,
                Color.FromArgb(15, 23, 42));

            for (int i = 0; i < pManager.ParamCount; i++)
                pManager[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddCurveParameter(
                "Outer Curves", "Out",
                "Curvas do contorno externo (silhueta + bordas externas) unidas.",
                GH_ParamAccess.list);

            pManager.AddCurveParameter(
                "Inner Curves", "In",
                "Curvas das arestas/vincos internos visíveis unidas.",
                GH_ParamAccess.list);

            pManager.AddTextParameter(
                "Status", "Info",
                "Resumo de objetos processados, arestas externas/internas e estilo ativo.",
                GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            _meshes.Clear();
            _passthroughCurves.Clear();
            _clipBox = BoundingBox.Empty;
            _vpCaches.Clear();
            _geometryVersion++;

            bool enabled = true;
            DA.GetData(9, ref enabled);
            IsEnabled = enabled;

            Color outerCol = Color.FromArgb(15, 23, 42);
            int outerW = 4;
            Color innerCol = Color.FromArgb(100, 116, 139);
            int innerW = 1;
            Color fillCol = Color.FromArgb(252, 252, 252);
            double fillOp = 1.0;
            double creaseDeg = 20.0;
            Color cutFillCol = Color.FromArgb(15, 23, 42);

            bool hasOCol = Params.Input[1].SourceCount > 0;
            bool hasOW = Params.Input[2].SourceCount > 0;
            bool hasICol = Params.Input[3].SourceCount > 0;
            bool hasIW = Params.Input[4].SourceCount > 0;
            bool hasFCol = Params.Input[5].SourceCount > 0;
            bool hasOp = Params.Input[6].SourceCount > 0;

            DA.GetData(1, ref outerCol);
            DA.GetData(2, ref outerW);
            DA.GetData(3, ref innerCol);
            DA.GetData(4, ref innerW);
            DA.GetData(5, ref fillCol);
            DA.GetData(6, ref fillOp);
            DA.GetData(7, ref creaseDeg);
            DA.GetData(11, ref cutFillCol);

            ApplyPresetDefaultsIfUnwired(
                hasOCol, hasOW, hasICol, hasIW, hasFCol, hasOp,
                ref outerCol, ref outerW, ref innerCol, ref innerW, ref fillCol, ref fillOp);

            OuterColor = outerCol;
            OuterWidth = Math.Max(0, Math.Min(16, outerW));
            InnerColor = innerCol;
            InnerWidth = Math.Max(0, Math.Min(12, innerW));
            FillColor = fillCol;
            FillOpacity = Math.Max(0.0, Math.Min(1.0, fillOp));
            CutFillColor = cutFillCol;
            CreaseAngleDeg = Math.Max(0.0, Math.Min(179.0, creaseDeg));

            _fillMaterial = BuildFillMaterial(FillColor, FillOpacity, FlatDiagramShading);
            _cutCapMaterial = BuildSolidPocheMaterial(CutFillColor);

            // Direção de vista opcional
            _hasExplicitViewDir = false;
            object dirObj = null;
            if (DA.GetData(8, ref dirObj) && dirObj != null)
            {
                if (TryExtractViewDirection(dirObj, out Vector3d towardCam))
                {
                    _hasExplicitViewDir = true;
                    _explicitTowardCamera = towardCam;
                }
            }

            // Plano de corte 3D opcional (qualquer angulação)
            _hasExplicitCutPlane = false;
            _explicitCutPlane = Plane.Unset;
            object cutObj = null;
            if (DA.GetData(10, ref cutObj) && cutObj != null)
            {
                if (TryExtractCutPlane(cutObj, out Plane cp))
                {
                    _hasExplicitCutPlane = true;
                    _explicitCutPlane = cp;
                }
            }

            if (!enabled)
            {
                CachedObjectCount = 0;
                LastOuterEdgeCount = 0;
                LastInnerEdgeCount = 0;
                DA.SetDataList(0, new List<Curve>());
                DA.SetDataList(1, new List<Curve>());
                DA.SetData(2, "Desabilitado (Enabled = False).");
                return;
            }

            var rawGeos = new List<IGH_Goo>();
            DA.GetDataList(0, rawGeos);

            foreach (IGH_Goo goo in rawGeos)
                IngestGeometry(goo);

            CachedObjectCount = _meshes.Count + _passthroughCurves.Count;

            // Determina câmera de referência para as saídas de curvas (Out / In)
            ResolveOutputCamera(out Vector3d towardCamOut, out Point3d camLocOut, out bool isPerspOut);

            var outLines = new List<Line>();
            var inLines = new List<Line>();
            PillOutlineEngine.ClassifyScene(
                _meshes,
                towardCamOut,
                camLocOut,
                isPerspOut,
                CreaseAngleDeg,
                BoundaryMode,
                outLines,
                inLines);

            LastOuterEdgeCount = outLines.Count + _passthroughCurves.Count;
            LastInnerEdgeCount = inLines.Count;

            List<Curve> outerCurves = PillOutlineEngine.JoinLinesToCurves(outLines);
            outerCurves.AddRange(_passthroughCurves);
            List<Curve> innerCurves = PillOutlineEngine.JoinLinesToCurves(inLines);

            DA.SetDataList(0, outerCurves);
            DA.SetDataList(1, innerCurves);
            DA.SetData(2,
                $"Preset: {GetPresetLabel(ActivePreset)} | Modo: {GetBoundaryModeLabel(BoundaryMode)} | Objetos: {CachedObjectCount} | " +
                $"Contorno Externo: {outerCurves.Count} curva(s) ({outLines.Count} segs, {OuterWidth}px) | " +
                $"Internas: {innerCurves.Count} curva(s) ({inLines.Count} segs, {InnerWidth}px) | " +
                $"Fill Opacity: {FillOpacity:F2}");
        }

        private void ApplyPresetDefaultsIfUnwired(
            bool hasOCol, bool hasOW, bool hasICol, bool hasIW, bool hasFCol, bool hasOp,
            ref Color oCol, ref int oW, ref Color iCol, ref int iW, ref Color fCol, ref double op)
        {
            switch (ActivePreset)
            {
                case PillOutlinePreset.ContoursOnly:
                    if (!hasOp) op = 0.0;
                    break;
                case PillOutlinePreset.OuterSilhouetteOnly:
                    if (!hasIW) iW = 0;
                    break;
                case PillOutlinePreset.SoftContext:
                    if (!hasOCol) oCol = Color.FromArgb(148, 163, 184);
                    if (!hasOW) oW = 2;
                    if (!hasICol) iCol = Color.FromArgb(203, 213, 225);
                    if (!hasIW) iW = 1;
                    if (!hasFCol) fCol = Color.FromArgb(250, 250, 250);
                    if (!hasOp) op = 1.0;
                    break;
            }
        }

        private static DisplayMaterial BuildSolidPocheMaterial(Color color)
        {
            return new DisplayMaterial
            {
                Diffuse = color,
                Emission = color,
                BackDiffuse = color,
                BackEmission = color,
                IsTwoSided = true,
                Specular = Color.Black,
                Transparency = 0.0,
                Shine = 0.0
            };
        }

        private static bool TryExtractCutPlane(object obj, out Plane plane)
        {
            plane = Plane.Unset;
            if (obj is IGH_Goo goo) obj = goo.ScriptVariable();
            if (obj == null) return false;

            if (obj is Plane pl && pl.IsValid)
            {
                plane = pl;
                return true;
            }
            if (obj is Line ln && ln.IsValid && ln.Length > 1e-6)
            {
                Vector3d dir = ln.Direction;
                dir.Z = 0.0;
                if (!dir.Unitize()) dir = Vector3d.XAxis;
                plane = new Plane(ln.From, dir, Vector3d.ZAxis);
                return plane.IsValid;
            }
            if (obj is Curve crv && crv.IsValid)
            {
                Point3d p0 = crv.PointAtStart;
                Point3d p1 = crv.PointAtEnd;
                Vector3d dir = p1 - p0;
                dir.Z = 0.0;
                if (dir.Unitize())
                {
                    plane = new Plane(p0, dir, Vector3d.ZAxis);
                    return plane.IsValid;
                }
            }
            if (obj is double d && !double.IsNaN(d) && !double.IsInfinity(d))
            {
                // Planta na altura Z: normal -Z mantém o que está abaixo de Z (convenção ClippingPlane)
                plane = new Plane(new Point3d(0, 0, d), Vector3d.XAxis, -Vector3d.YAxis);
                return true;
            }
            if (obj is int iv)
            {
                plane = new Plane(new Point3d(0, 0, iv), Vector3d.XAxis, -Vector3d.YAxis);
                return true;
            }
            return false;
        }

        private bool TryResolveActiveCutPlaneForViewport(RhinoViewport vp, out Plane cutPlane)
        {
            cutPlane = Plane.Unset;
            if (_hasExplicitCutPlane && _explicitCutPlane.IsValid)
            {
                cutPlane = _explicitCutPlane;
                return true;
            }
            if (!AutoDetectRhinoClippingPlane || vp == null) return false;

            var doc = RhinoDoc.ActiveDoc;
            if (doc?.Objects == null) return false;

            try
            {
                bool TryFindOn(RhinoViewport candidate, out Plane found)
                {
                    found = Plane.Unset;
                    if (candidate == null) return false;
                    var clips = doc.Objects.FindClippingPlanesForViewport(candidate);
                    if (clips == null || clips.Length == 0) return false;
                    for (int i = 0; i < clips.Length; i++)
                    {
                        var cpo = clips[i];
                        if (cpo == null || cpo.IsDeleted) continue;
                        var geom = cpo.ClippingPlaneGeometry;
                        if (geom != null && geom.Plane.IsValid)
                        {
                            found = geom.Plane;
                            return true;
                        }
                    }
                    return false;
                }

                if (TryFindOn(vp, out cutPlane)) return true;

                // Durante ViewCapture.CaptureToBitmap (Pill Viewport 3D Capture), o Rhino cria um clone offscreen
                // do viewport com novo Id; fazemos fallback pelo nome do viewport e pelo viewport ativo do documento.
                if (!string.IsNullOrWhiteSpace(vp.Name))
                {
                    RhinoView named = doc.Views?.Find(vp.Name, false);
                    if (named != null && TryFindOn(named.ActiveViewport, out cutPlane)) return true;
                }
                if (doc.Views?.ActiveView != null && TryFindOn(doc.Views.ActiveView.ActiveViewport, out cutPlane))
                    return true;
            }
            catch { }
            return false;
        }

        private ViewportEdgeCache GetOrUpdateViewportCache(RhinoViewport vp)
        {
            Guid vpId = vp != null ? vp.Id : Guid.Empty;

            Vector3d towardCam;
            Point3d camLoc = Point3d.Origin;
            bool isPersp = false;

            if (_hasExplicitViewDir || !LiveViewportSilhouette || vp == null)
            {
                ResolveOutputCamera(out towardCam, out camLoc, out isPersp);
            }
            else
            {
                towardCam = -vp.CameraDirection;
                if (!towardCam.Unitize()) towardCam = Vector3d.ZAxis;
                camLoc = vp.CameraLocation;
                isPersp = vp.IsPerspectiveProjection;
            }

            bool hasCut = TryResolveActiveCutPlaneForViewport(vp, out Plane cutPlane);
            string cutKey = hasCut
                ? $"{cutPlane.Origin.X:F3},{cutPlane.Origin.Y:F3},{cutPlane.Origin.Z:F3}|{cutPlane.ZAxis.X:F3},{cutPlane.ZAxis.Y:F3},{cutPlane.ZAxis.Z:F3}|{CutFillColor.ToArgb()}"
                : "NOCUT";

            string camKey = isPersp
                ? $"P:{camLoc.X:F2},{camLoc.Y:F2},{camLoc.Z:F2}|{towardCam.X:F3},{towardCam.Y:F3},{towardCam.Z:F3}|{CreaseAngleDeg:F1}|{(int)BoundaryMode}"
                : $"O:{towardCam.X:F4},{towardCam.Y:F4},{towardCam.Z:F4}|{CreaseAngleDeg:F1}|{(int)BoundaryMode}";

            if (!_vpCaches.TryGetValue(vpId, out ViewportEdgeCache cache))
            {
                cache = new ViewportEdgeCache();
                _vpCaches[vpId] = cache;
            }

            bool needCutUpdate = cache.GeometryVersion != _geometryVersion || cache.CutKey != cutKey;
            bool needEdgeUpdate = needCutUpdate || cache.CameraKey != camKey;

            if (needCutUpdate)
            {
                cache.CapMeshes.Clear();
                cache.CapTriangles.Clear();
                cache.ClippedFillMeshes.Clear();
                cache.CutBoundaryCurves.Clear();
                cache.HasActiveCut = hasCut;

                if (hasCut)
                {
                    PillOutlineEngine.ComputeSectionCaps(_meshes, cutPlane, out List<Mesh> caps, out List<Curve> bounds);
                    for (int ci = 0; ci < caps.Count; ci++)
                    {
                        Mesh cm = caps[ci];
                        if (cm == null) continue;
                        cm.VertexColors.CreateMonotoneMesh(CutFillColor);
                        cache.CapMeshes.Add(cm);

                        // Pré-extrai triângulos para DrawPolygon em DrawViewportWires (100% imune ao modo Arctic/ViewCapture!)
                        for (int fi = 0; fi < cm.Faces.Count; fi++)
                        {
                            MeshFace f = cm.Faces[fi];
                            Point3d a = cm.Vertices[f.A];
                            Point3d b = cm.Vertices[f.B];
                            Point3d c = cm.Vertices[f.C];
                            cache.CapTriangles.Add(new[] { a, b, c });
                            if (f.IsQuad)
                            {
                                Point3d d = cm.Vertices[f.D];
                                cache.CapTriangles.Add(new[] { a, c, d });
                            }
                        }
                    }
                    cache.CutBoundaryCurves.AddRange(bounds);

                    // Constrói malha de preenchimento JÁ RECORTADA pelo plano de corte para que ViewCapture/Arctic
                    // nunca desenhe a coberta ou pavimentos superiores por cima da planta cortada!
                    for (int mi = 0; mi < _meshes.Count; mi++)
                    {
                        PillOutlineMeshData clippedData = PillOutlineEngine.ClipMeshDataToPlane(_meshes[mi], cutPlane);
                        Mesh clippedMesh = BuildMeshFromTriangles(clippedData?.Triangles);
                        if (clippedMesh != null) cache.ClippedFillMeshes.Add(clippedMesh);
                    }
                }
                cache.CutKey = cutKey;
            }

            if (needEdgeUpdate)
            {
                cache.OuterLines.Clear();
                cache.InnerLines.Clear();

                IList<PillOutlineMeshData> activeMeshes = _meshes;
                if (hasCut)
                {
                    var clipped = new List<PillOutlineMeshData>(_meshes.Count);
                    for (int i = 0; i < _meshes.Count; i++)
                        clipped.Add(PillOutlineEngine.ClipMeshDataToPlane(_meshes[i], cutPlane));
                    activeMeshes = clipped;
                }

                PillOutlineEngine.ClassifyScene(
                    activeMeshes,
                    towardCam,
                    camLoc,
                    isPersp,
                    CreaseAngleDeg,
                    BoundaryMode,
                    cache.OuterLines,
                    cache.InnerLines);

                cache.GeometryVersion = _geometryVersion;
                cache.CameraKey = camKey;
            }

            return cache;
        }

        private static Mesh BuildMeshFromTriangles(PillOutlineTriangle[] tris)
        {
            if (tris == null || tris.Length == 0) return null;
            var mesh = new Mesh();
            for (int i = 0; i < tris.Length; i++)
            {
                int baseIdx = mesh.Vertices.Count;
                mesh.Vertices.Add(tris[i].A);
                mesh.Vertices.Add(tris[i].B);
                mesh.Vertices.Add(tris[i].C);
                mesh.Faces.AddFace(baseIdx, baseIdx + 1, baseIdx + 2);
            }
            mesh.Normals.ComputeNormals();
            return mesh.Faces.Count > 0 ? mesh : null;
        }

        private static DisplayMaterial BuildFillMaterial(Color color, double opacity, bool flatShading)
        {
            var mat = new DisplayMaterial
            {
                Diffuse = color,
                Transparency = 1.0 - opacity,
                Shine = 0.0
            };
            if (flatShading)
            {
                // Iluminação ambiente/emissiva suave para manter faces brancas limpas como diagrama arquitetônico
                mat.Emission = Color.FromArgb(
                    (int)Math.Round(color.R * 0.45),
                    (int)Math.Round(color.G * 0.45),
                    (int)Math.Round(color.B * 0.45));
                mat.Specular = Color.Black;
            }
            return mat;
        }

        private void IngestGeometry(IGH_Goo goo)
        {
            if (goo == null) return;
            object raw = goo.ScriptVariable();
            if (raw == null) return;

            PillOutlineMeshData data = null;
            if (raw is Mesh m)
            {
                data = PillOutlineEngine.PrepareFromMesh(m);
            }
            else if (raw is Brep b)
            {
                data = PillOutlineEngine.PrepareFromBrep(b);
            }
            else if (raw is Extrusion ex)
            {
                Brep eb = ex.ToBrep();
                if (eb != null) data = PillOutlineEngine.PrepareFromBrep(eb);
            }
            else if (raw is Surface srf)
            {
                Brep sb = srf.ToBrep();
                if (sb != null) data = PillOutlineEngine.PrepareFromBrep(sb);
            }
            else if (raw is Box bx && bx.IsValid)
            {
                Brep bb = bx.ToBrep();
                if (bb != null) data = PillOutlineEngine.PrepareFromBrep(bb);
            }
            else if (raw is SubD sd && sd.IsValid)
            {
                Mesh sm = Mesh.CreateFromSubD(sd, 2);
                if (sm != null) data = PillOutlineEngine.PrepareFromMesh(sm);
            }
            else if (raw is Curve crv && crv.IsValid)
            {
                Curve dup = crv.DuplicateCurve();
                _passthroughCurves.Add(dup);
                _clipBox.Union(dup.GetBoundingBox(false));
                return;
            }
            else if (raw is Line ln && ln.IsValid)
            {
                var lc = new LineCurve(ln);
                _passthroughCurves.Add(lc);
                _clipBox.Union(lc.GetBoundingBox(false));
                return;
            }
            else if (raw is Polyline pl && pl.IsValid && pl.Count >= 2)
            {
                var plc = new PolylineCurve(pl);
                _passthroughCurves.Add(plc);
                _clipBox.Union(plc.GetBoundingBox(false));
                return;
            }

            if (data != null)
            {
                _meshes.Add(data);
                _clipBox.Union(data.Bounds);
            }
        }

        private static bool TryExtractViewDirection(object obj, out Vector3d towardCameraUnit)
        {
            towardCameraUnit = new Vector3d(1, -1, 1);
            if (obj is IGH_Goo goo) obj = goo.ScriptVariable();

            if (obj is Vector3d v && v.IsValid && v.Length > 1e-9)
            {
                v.Unitize();
                towardCameraUnit = v;
                return true;
            }
            if (obj is Plane pl && pl.IsValid)
            {
                Vector3d z = pl.ZAxis;
                if (z.Unitize())
                {
                    towardCameraUnit = z;
                    return true;
                }
            }
            if (obj is Line ln && ln.IsValid && ln.Length > 1e-9)
            {
                Vector3d d = ln.Direction;
                d.Unitize();
                towardCameraUnit = d;
                return true;
            }
            return false;
        }

        private void ResolveOutputCamera(out Vector3d towardCameraUnit, out Point3d cameraLocation, out bool isPerspective)
        {
            if (_hasExplicitViewDir)
            {
                towardCameraUnit = _explicitTowardCamera;
                cameraLocation = Point3d.Origin;
                isPerspective = false;
                return;
            }

            var vp = RhinoDoc.ActiveDoc?.Views?.ActiveView?.ActiveViewport;
            if (vp != null)
            {
                Vector3d dir = -vp.CameraDirection;
                if (dir.Unitize())
                {
                    towardCameraUnit = dir;
                    cameraLocation = vp.CameraLocation;
                    isPerspective = vp.IsPerspectiveProjection;
                    return;
                }
            }

            towardCameraUnit = new Vector3d(1, -1, 1);
            towardCameraUnit.Unitize();
            cameraLocation = Point3d.Origin;
            isPerspective = false;
        }

        public override BoundingBox ClippingBox => _clipBox.IsValid ? _clipBox : base.ClippingBox;

        public override void DrawViewportMeshes(IGH_PreviewArgs args)
        {
            if (!IsEnabled || (this.Hidden && !this.Locked)) return;
            if (_meshes.Count == 0) return;

            ViewportEdgeCache cache = GetOrUpdateViewportCache(args?.Viewport);

            if (FillOpacity > 0.005)
            {
                DisplayMaterial mat = _fillMaterial ?? BuildFillMaterial(FillColor, FillOpacity, FlatDiagramShading);
                if (cache.HasActiveCut)
                {
                    for (int i = 0; i < cache.ClippedFillMeshes.Count; i++)
                    {
                        Mesh cm = cache.ClippedFillMeshes[i];
                        if (cm != null) args.Display.DrawMeshShaded(cm, mat);
                    }
                }
                else
                {
                    for (int i = 0; i < _meshes.Count; i++)
                    {
                        Mesh m = _meshes[i].RenderMesh;
                        if (m != null) args.Display.DrawMeshShaded(m, mat);
                    }
                }
            }

            // Desenha tampas sólidas (pochê) no passe de malha (para z-buffer / modos sombreados)
            if (cache.CapMeshes.Count > 0)
            {
                for (int i = 0; i < cache.CapMeshes.Count; i++)
                {
                    Mesh cm = cache.CapMeshes[i];
                    if (cm != null) args.Display.DrawMeshFalseColors(cm);
                }
            }
        }

        public override void DrawViewportWires(IGH_PreviewArgs args)
        {
            if (!IsEnabled || (this.Hidden && !this.Locked)) return;
            if (_meshes.Count == 0 && _passthroughCurves.Count == 0) return;

            ViewportEdgeCache cache = GetOrUpdateViewportCache(args?.Viewport);

            // 1) Desenha primeiro as arestas internas (finas)
            if (InnerWidth > 0 && cache.InnerLines.Count > 0)
            {
                args.Display.DrawLines(cache.InnerLines, InnerColor, InnerWidth);
            }

            // 2) Desenha preenchimento sólido (pochê) também no passe de wires via DrawPolygon:
            //    garante cor sólida exata mesmo quando o Pill Viewport 3D Capture usa modo Arctic!
            if (cache.CapTriangles.Count > 0)
            {
                for (int i = 0; i < cache.CapTriangles.Count; i++)
                    args.Display.DrawPolygon(cache.CapTriangles[i], CutFillColor, true);
            }

            // 3) Desenha o contorno das seções cortadas (bordas do pochê)
            if (cache.CutBoundaryCurves.Count > 0)
            {
                int cutW = Math.Max(1, Math.Min(OuterWidth > 0 ? OuterWidth : 2, 3));
                for (int i = 0; i < cache.CutBoundaryCurves.Count; i++)
                    if (cache.CutBoundaryCurves[i] != null)
                        args.Display.DrawCurve(cache.CutBoundaryCurves[i], CutFillColor, cutW);
            }

            // 3) Desenha por cima o contorno externo (silhueta grossa) para sempre prevalecer nos cantos
            if (OuterWidth > 0)
            {
                if (cache.OuterLines.Count > 0)
                    args.Display.DrawLines(cache.OuterLines, OuterColor, OuterWidth);

                for (int i = 0; i < _passthroughCurves.Count; i++)
                    if (_passthroughCurves[i] != null)
                        args.Display.DrawCurve(_passthroughCurves[i], OuterColor, OuterWidth);
            }
        }

        public static string GetBoundaryModeLabel(PillOutlineBoundaryMode mode)
        {
            return mode switch
            {
                PillOutlineBoundaryMode.GlobalOuter => "Externo Global (edifício único)",
                PillOutlineBoundaryMode.PerObjectOuter => "Externo por Objeto (vários blocos)",
                PillOutlineBoundaryMode.LocalSilhouette => "Silhueta Local (todas as bordas)",
                _ => "Externo Global"
            };
        }

        public static string GetPresetLabel(PillOutlinePreset preset)
        {
            return preset switch
            {
                PillOutlinePreset.ArchitecturalDiagram => "Diagrama Arq.",
                PillOutlinePreset.ContoursOnly => "Só Contornos",
                PillOutlinePreset.OuterSilhouetteOnly => "Só Silhueta",
                PillOutlinePreset.SoftContext => "Contexto Suave",
                _ => "Diagrama Arq."
            };
        }

        public void CyclePreset()
        {
            RecordUndoEvent("Alternar Preset Pill Outline");
            ActivePreset = (PillOutlinePreset)(((int)ActivePreset + 1) % 4);
            ExpireSolution(true);
        }

        protected override void AppendAdditionalComponentMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalComponentMenuItems(menu);
            Menu_AppendSeparator(menu);

            foreach (PillOutlineBoundaryMode bm in Enum.GetValues(typeof(PillOutlineBoundaryMode)))
            {
                PillOutlineBoundaryMode localMode = bm;
                Menu_AppendItem(menu, $"Contorno: {GetBoundaryModeLabel(localMode)}", (s, e) =>
                {
                    RecordUndoEvent("Modo Contorno Pill Outline");
                    BoundaryMode = localMode;
                    _vpCaches.Clear();
                    ExpireSolution(true);
                }, true, BoundaryMode == localMode);
            }

            Menu_AppendSeparator(menu);

            foreach (PillOutlinePreset p in Enum.GetValues(typeof(PillOutlinePreset)))
            {
                PillOutlinePreset localPreset = p;
                Menu_AppendItem(menu, $"Preset: {GetPresetLabel(localPreset)}", (s, e) =>
                {
                    RecordUndoEvent("Preset Pill Outline");
                    ActivePreset = localPreset;
                    ExpireSolution(true);
                }, true, ActivePreset == localPreset);
            }

            Menu_AppendSeparator(menu);

            Menu_AppendItem(menu, "Silhueta em tempo real no Viewport (ao orbitar)", (s, e) =>
            {
                RecordUndoEvent("Toggle LiveViewportSilhouette");
                LiveViewportSilhouette = !LiveViewportSilhouette;
                _vpCaches.Clear();
                ExpireSolution(true);
            }, true, LiveViewportSilhouette);

            Menu_AppendItem(menu, "Detectar Clipping Plane ativo do Rhino (pochê automático)", (s, e) =>
            {
                RecordUndoEvent("Toggle AutoDetectRhinoClippingPlane");
                AutoDetectRhinoClippingPlane = !AutoDetectRhinoClippingPlane;
                _vpCaches.Clear();
                ExpireSolution(true);
            }, true, AutoDetectRhinoClippingPlane);

            Menu_AppendItem(menu, "Sombreamento claro tipo diagrama arquitetônico", (s, e) =>
            {
                RecordUndoEvent("Toggle FlatDiagramShading");
                FlatDiagramShading = !FlatDiagramShading;
                ExpireSolution(true);
            }, true, FlatDiagramShading);

            Menu_AppendSeparator(menu);

            Menu_AppendItem(menu, "Atualizar curvas (Out/In) da câmera atual", (s, e) =>
            {
                ExpireSolution(true);
            });
        }

        public override bool Write(GH_IWriter writer)
        {
            writer.SetInt32("ActivePreset", (int)ActivePreset);
            writer.SetInt32("BoundaryMode", (int)BoundaryMode);
            writer.SetBoolean("LiveViewportSilhouette", LiveViewportSilhouette);
            writer.SetBoolean("FlatDiagramShading", FlatDiagramShading);
            writer.SetBoolean("AutoDetectRhinoClippingPlane", AutoDetectRhinoClippingPlane);
            return base.Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            if (reader.ItemExists("ActivePreset"))
                ActivePreset = (PillOutlinePreset)reader.GetInt32("ActivePreset");
            if (reader.ItemExists("BoundaryMode"))
                BoundaryMode = (PillOutlineBoundaryMode)reader.GetInt32("BoundaryMode");
            if (reader.ItemExists("LiveViewportSilhouette"))
                LiveViewportSilhouette = reader.GetBoolean("LiveViewportSilhouette");
            if (reader.ItemExists("FlatDiagramShading"))
                FlatDiagramShading = reader.GetBoolean("FlatDiagramShading");
            if (reader.ItemExists("AutoDetectRhinoClippingPlane"))
                AutoDetectRhinoClippingPlane = reader.GetBoolean("AutoDetectRhinoClippingPlane");
            return base.Read(reader);
        }
    }

    public class PillOutline_Attributes : GH_ComponentAttributes
    {
        private RectangleF m_btnPresetRect;

        public PillOutline_Attributes(PillOutline_Component owner) : base(owner) { }

        protected override void Layout()
        {
            base.Layout();
            const float footerH = 30f;
            float targetW = Math.Max(Bounds.Width, 215f);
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
            m_btnPresetRect = new RectangleF(rec.Left + 8f, rec.Bottom + 3f, rec.Width - 16f, footerH - 6f);
            Bounds = new RectangleF(rec.X, rec.Y, rec.Width, rec.Height + footerH);
        }

        protected override void Render(GH_Canvas canvas, Graphics graphics, GH_CanvasChannel channel)
        {
            base.Render(canvas, graphics, channel);
            if (channel != GH_CanvasChannel.Objects) return;
            if (!(Owner is PillOutline_Component comp)) return;

            Color bg = comp.IsEnabled
                ? Color.FromArgb(238, 30, 41, 59)
                : Color.FromArgb(220, 100, 116, 139);

            using (var path = RoundedRect(m_btnPresetRect, 5f))
            using (var br = new SolidBrush(bg))
            using (var pen = new Pen(Color.FromArgb(140, 255, 255, 255), 0.9f))
            {
                graphics.FillPath(br, path);
                graphics.DrawPath(pen, path);
            }

            // Mini amostra visual: quadrado com preenchimento + borda externa na cor OuterColor + traço interno InnerColor
            var swatch = new RectangleF(m_btnPresetRect.X + 6f, m_btnPresetRect.Y + 4f, 15f, m_btnPresetRect.Height - 8f);
            if (comp.FillOpacity > 0.05)
            {
                using (var fBr = new SolidBrush(comp.FillColor))
                    graphics.FillRectangle(fBr, swatch);
            }
            if (comp.InnerWidth > 0)
            {
                using (var iPen = new Pen(comp.InnerColor, 1.0f))
                    graphics.DrawLine(iPen, swatch.Left + 3f, swatch.Top + swatch.Height * 0.5f, swatch.Right - 3f, swatch.Top + swatch.Height * 0.5f);
            }
            if (comp.OuterWidth > 0)
            {
                using (var oPen = new Pen(comp.OuterColor, 2.0f))
                    graphics.DrawRectangle(oPen, swatch.X, swatch.Y, swatch.Width, swatch.Height);
            }

            string lbl = comp.IsEnabled
                ? $"{PillOutline_Component.GetPresetLabel(comp.ActivePreset)} · {comp.OuterWidth}/{comp.InnerWidth}px ({comp.CachedObjectCount})"
                : "DESATIVADO";

            var txtRect = new RectangleF(swatch.Right + 5f, m_btnPresetRect.Y, m_btnPresetRect.Right - swatch.Right - 8f, m_btnPresetRect.Height);
            using (var f = new Font("Segoe UI", 7.1f, FontStyle.Bold))
            using (var tBr = new SolidBrush(Color.White))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
            {
                graphics.DrawString(lbl, f, tBr, txtRect, sf);
            }
        }

        public override GH_ObjectResponse RespondToMouseDown(GH_Canvas sender, GH_CanvasMouseEvent e)
        {
            if (e.Button == MouseButtons.Left && m_btnPresetRect.Contains(e.CanvasLocation))
            {
                if (Owner is PillOutline_Component comp)
                {
                    comp.CyclePreset();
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
