using GH_IO.Serialization;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text;
using System.Windows.Forms;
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
    /// Componente no estilo "Pill" que gera e orienta vistas e câmeras 3D no Rhino
    /// a partir da Bounding Box do modelo e de um vetor de orientação da frente.
    /// Gera vistas isométricas (NE, NW, SE, SW), ortogonais (Front, Back, Left, Right, Top, Bottom)
    /// e perspectiva, configurando o Viewport em tempo real, gravando Named Views no Rhino
    /// e exportando nomes e títulos formatados para alimentar diretamente o Pill Viewport 3D Capture.
    /// </summary>
    public class PillViewGenerator_Component : GH_Component
    {
        // ==========================================
        // PROPRIEDADES E CONFIGURAÇÕES
        // ==========================================
        public int ActiveViewIndex = 0;
        public string PresetPrefix = "Model";
        public double PresetPadding = 1.15;
        public bool AutoApplyToViewport = true;
        public bool AutoSaveNamedViews = false;
        public string TargetViewportName = "Perspective";
        public string ProjectionMode = "Auto"; // "Auto", "Parallel", "Perspective"
        public bool AutoAlignToGeometry = true;

        // Cache das Vistas Calculadas
        public List<ViewDefinition> GeneratedViews { get; private set; } = new List<ViewDefinition>();
        public ViewDefinition ActiveViewDef { get; private set; } = null;
        public BoundingBox CurrentBBox { get; private set; } = BoundingBox.Unset;
        public Vector3d CurrentModelDirection { get; private set; } = Vector3d.YAxis;
        public string CurrentAlignSource { get; private set; } = "World XY (0.0°)";
        public Color CategoryColor => Color.FromArgb(14, 165, 233); // Cyan Elétrico Glaux Visual

        // Triggers de Ação Manual
        private bool _forceApply = false;
        private bool _forceSaveNamedViews = false;

        public PillViewGenerator_Component()
            : base(
                "Pill View Generator",
                "PillViewGen",
                "Configura câmeras e gera vistas no Rhino a partir de um Bounding Box e vetor de orientação do modelo. Suporta vistas isométricas (NE, NW, SE, SW), ortogonais (Front, Back, Left, Right, Top, Bottom) e perspectiva, com enquadramento automático, criação de Named Views e exportação de metadados prontos para o Pill Viewport 3D Capture.",
                "Glaux Tools",
                "Visual")
        {
        }

        public override Guid ComponentGuid => new Guid("b7110015-e1ef-4000-8000-000000000015");

        protected override Bitmap Icon => GlauxToolsIcons.PillViewGenerator;

        public override GH_Exposure Exposure => GH_Exposure.primary;

        public override void CreateAttributes()
        {
            m_attributes = new PillViewGenerator_Attributes(this);
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddGenericParameter(
                "Bounding Box / Geometry", "BBox",
                "Bounding Box ou geometria(s) do modelo a enquadrar (Brep, Mesh, Curve, SubD, etc.). Se múltiplas geometrias forem fornecidas, calcula a união das caixas delimitadoras automaticamente.",
                GH_ParamAccess.list);

            pManager.AddVectorParameter(
                "Direction", "Dir",
                "Vetor de orientação do modelo que define a 'Frente' ou eixo principal (ex.: Y=(0,1,0) para Norte/Frontal arquitetônico padrão). Se omitido, adota Y=(0,1,0).",
                GH_ParamAccess.item,
                Vector3d.YAxis);

            pManager.AddTextParameter(
                "Views", "Views",
                "Vistas a gerar. Aceita nomes individuais ('Isometric NE', 'Front', 'Top', etc.), grupos ('All', 'All Isometric', 'All Orthogonal') ou lista de vistas. Se omitido, gera 'All' (11 vistas).",
                GH_ParamAccess.list);

            pManager.AddIntegerParameter(
                "Active Index", "Idx",
                "Índice da vista ativa a aplicar ao Viewport e emitir em ActiveName/ActiveTitle (0 = primeira vista). Conecte um Slider ou Pill Pulse Timer para alternar entre vistas automaticamente.",
                GH_ParamAccess.item,
                0);

            pManager.AddTextParameter(
                "Prefix", "Name",
                "Prefixo ou nome base para nomenclatura de arquivos e títulos editoriais (ex.: 'Auditorio', 'Edificio_A'). Padrão: 'Model'.",
                GH_ParamAccess.item,
                "Model");

            pManager.AddNumberParameter(
                "Padding", "Pad",
                "Fator de enquadramento ao redor do Bounding Box (ex.: 1.15 = 15% de margem extra; valores entre 0.1 e 0.99 aproximam o zoom da câmera sobre o centro). Padrão: 1.15.",
                GH_ParamAccess.item,
                1.15);

            pManager.AddBooleanParameter(
                "Apply to Viewport", "Apply",
                "Gatilho para aplicar a câmera da vista ativa diretamente ao Viewport do Rhino (True = reorienta o viewport em tempo real). Padrão: True.",
                GH_ParamAccess.item,
                true);

            pManager.AddBooleanParameter(
                "Save Named Views", "Save",
                "Salvar/atualizar todas as vistas geradas na tabela de Named Views do documento ativo do Rhino (True = grava vistas nomeadas). Padrão: False.",
                GH_ParamAccess.item,
                false);

            pManager.AddTextParameter(
                "Target Viewport", "Vp",
                "Nome do Viewport do Rhino a ser modificado (ex.: 'Perspective', 'Top', 'Front'). Se vazio ou omitido, adota 'Perspective' ou o Viewport ativo.",
                GH_ParamAccess.item,
                "Perspective");

            pManager.AddTextParameter(
                "Projection", "Proj",
                "Modo de projeção da câmera:\n- 'Auto' (Paralela para Ortogonais e Isométricas, Perspectiva para Perspectiva)\n- 'Parallel' (Axonométrica pura)\n- 'Perspective' (Perspectiva com ponto de fuga)",
                GH_ParamAccess.item,
                "Auto");

            // Acrescentada por último (índice 10) para preservar fios de arquivos .gh existentes
            pManager.AddGenericParameter(
                "Axis / Plane", "Axis",
                "Plano, Box orientado, Vetor, Linha, Curva ou Ângulo (em graus) opcional para alinhar as câmeras (isométricas, fachadas e planta) ao eixo real do objeto.\nSe omitido e 'Dir' também não estiver conectado, o modo Automático detecta o ângulo principal do Box ou da geometria conectada.",
                GH_ParamAccess.item);

            // Índice 11: Cortes 3D vinculados a cada vista (planta Z, corte lateral/longitudinal, linha ou qualquer Plane 3D)
            pManager.AddGenericParameter(
                "Cut Planes / Z", "Cut",
                "Corte opcional vinculado a cada vista (lista 1-a-1 com Views ou 1 corte para todas).\n" +
                "Aceita:\n" +
                "• Qualquer Plane 3D (planta, corte lateral, longitudinal ou inclinado em qualquer ângulo);\n" +
                "• Line / Curve (gera corte vertical ao longo da linha);\n" +
                "• Número Z (ex.: 1.5, 4.8, 8.1 para planta de cada pavimento);\n" +
                "• Texto: 'none' / '-' (sem corte), 'Z=1.5', 'X=5.0', 'Y=3.0', 'Slice=0.5' (corte perpendicular à câmera no meio do modelo) ou 'Angle=45' (corte vertical rotacionado).",
                GH_ParamAccess.list);

            pManager[0].Optional = false;
            pManager[1].Optional = true;
            pManager[2].Optional = true;
            pManager[3].Optional = true;
            pManager[4].Optional = true;
            pManager[5].Optional = true;
            pManager[6].Optional = true;
            pManager[7].Optional = true;
            pManager[8].Optional = true;
            pManager[9].Optional = true;
            pManager[10].Optional = true;
            pManager[11].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter(
                "View", "V",
                "Nome do Viewport do Rhino configurado (ex.: 'Perspective'). Conecte diretamente à entrada 'View (V)' do Pill Viewport 3D Capture.",
                GH_ParamAccess.item);

            pManager.AddTextParameter(
                "Active Name", "AName",
                "Nome de arquivo padronizado da vista ativa selecionada (ex.: 'Model_Isometric_NE'). Conecte diretamente à entrada 'FileName (Name)' do Pill Viewport 3D Capture.",
                GH_ParamAccess.item);

            pManager.AddTextParameter(
                "Active Title", "ATtl",
                "Título editorial formatado da vista ativa selecionada (ex.: 'Vista Isométrica NE — Model'). Conecte diretamente à entrada 'Title (Ttl)' do Pill Viewport 3D Capture.",
                GH_ParamAccess.item);

            pManager.AddTextParameter(
                "File Names", "Names",
                "Lista completa de nomes de arquivos padronizados para todas as vistas geradas.",
                GH_ParamAccess.list);

            pManager.AddTextParameter(
                "Titles", "Titles",
                "Lista completa de títulos editoriais padronizados para todas as vistas geradas.",
                GH_ParamAccess.list);

            pManager.AddTextParameter(
                "View Names", "Views",
                "Lista de identificadores/rótulos das vistas geradas (ex.: 'Isometric_NE', 'Front', 'Top').",
                GH_ParamAccess.list);

            pManager.AddPointParameter(
                "Cameras", "Cam",
                "Pontos de posição 3D da câmera no espaço para cada vista.",
                GH_ParamAccess.list);

            pManager.AddPointParameter(
                "Target", "Tgt",
                "Ponto de mira/alvo central da câmera no espaço (centro geométrico do Bounding Box).",
                GH_ParamAccess.item);

            pManager.AddPlaneParameter(
                "Planes", "Pl",
                "Planos de visualização para cada vista (Origem no Target, Z apontando para a Câmera, Y no vetor Up da Câmera).",
                GH_ParamAccess.list);

            pManager.AddTextParameter(
                "Data", "D",
                "Relatório analítico em texto com a tabela de todas as vistas geradas, coordenadas de câmera, vetores de mira e ângulos.",
                GH_ParamAccess.item);

            // Índice 10: Plano de corte ativo vinculado à vista atual (pronto para ligar no Pill Outline -> Cut)
            pManager.AddPlaneParameter(
                "Active Cut Plane", "CutPl",
                "Plano de corte 3D ativo da vista selecionada (ou Unset quando a vista não tem corte). Conecte em 'Cut Plane (Cut)' do Pill Outline para gerar o pochê preto automaticamente.",
                GH_ParamAccess.item);

            // Oculta por padrão os planos/pontos auxiliares no viewport do Rhino para não poluir plantas e capturas
            if (pManager[6] is IGH_PreviewObject pCam) pCam.Hidden = true;
            if (pManager[7] is IGH_PreviewObject pTgt) pTgt.Hidden = true;
            if (pManager[8] is IGH_PreviewObject pPln) pPln.Hidden = true;
            if (pManager[10] is IGH_PreviewObject pCut) pCut.Hidden = true;
        }

        public bool ShowPreviewGuides { get; set; } = false;
        public bool ShowCutWidgetInRhino { get; set; } = false;

        public override void DrawViewportWires(IGH_PreviewArgs args)
        {
            if (!ShowPreviewGuides) return;
            base.DrawViewportWires(args);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            // 1. Extração do Bounding Box (suporta múltiplos objetos e geometrias)
            var geomList = new List<object>();
            if (!DA.GetDataList(0, geomList) || geomList == null || geomList.Count == 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Conecte um Bounding Box ou geometria(s) na entrada 'BBox'.");
                ClearOutputs(DA);
                return;
            }

            BoundingBox totalBbox = BoundingBox.Unset;
            foreach (var item in geomList)
            {
                if (item == null) continue;
                if (item is BoundingBox bb && bb.IsValid)
                {
                    totalBbox.Union(bb);
                }
                else if (item is GH_Box ghBox && ghBox.Value.IsValid)
                {
                    totalBbox.Union(ghBox.Value.BoundingBox);
                }
                else if (item is IGH_GeometricGoo goo)
                {
                    BoundingBox b = BoundingBox.Unset;
                    if (goo is GH_Brep gb && gb.Value != null) b = gb.Value.GetBoundingBox(true);
                    else if (goo is GH_Mesh gm && gm.Value != null) b = gm.Value.GetBoundingBox(true);
                    else if (goo is GH_Curve gc && gc.Value != null) b = gc.Value.GetBoundingBox(true);
                    else if (goo is GH_Surface gs && gs.Value != null) b = gs.Value.GetBoundingBox(true);
                    else if (goo is GH_Point gp) b = new BoundingBox(gp.Value, gp.Value);
                    else
                    {
                        try
                        {
                            dynamic dyn = goo;
                            if (dyn.Value != null) b = dyn.Value.GetBoundingBox(true);
                        }
                        catch { }
                    }
                    if (b.IsValid) totalBbox.Union(b);
                }
                else if (item is GeometryBase geom)
                {
                    var b = geom.GetBoundingBox(true);
                    if (b.IsValid) totalBbox.Union(b);
                }
            }

            if (!totalBbox.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Não foi possível calcular uma Bounding Box válida a partir das geometrias fornecidas.");
                ClearOutputs(DA);
                return;
            }
            CurrentBBox = totalBbox;

            // 2. Orientação do Modelo (Frente) — Prioridade: Axis (10) -> Dir conectado (1) -> Auto-Detecção (Box/Geometria) -> World XY
            Vector3d inDir = Vector3d.YAxis;
            string alignSource = "World XY (0.0°)";

            object rawAxis = null;
            bool hasExplicitAxis = Params.Input.Count > 10 && DA.GetData(10, ref rawAxis) && rawAxis != null;
            bool hasExplicitDir = Params.Input.Count > 1 && Params.Input[1].SourceCount > 0;

            if (hasExplicitAxis && TryParseAxisDirection(rawAxis, out Vector3d axisFront, out double axisDeg))
            {
                inDir = axisFront;
                alignSource = $"Eixo Explícito ({axisDeg:F1}°)";
            }
            else if (hasExplicitDir)
            {
                DA.GetData(1, ref inDir);
                if (!inDir.IsValid || inDir.Length < 1e-6) inDir = Vector3d.YAxis;
                double dirDeg = Math.Atan2(-inDir.X, inDir.Y) * (180.0 / Math.PI);
                alignSource = $"Direção Manual ({dirDeg:F1}°)";
            }
            else if (AutoAlignToGeometry && TryDetectGeometryAxis(geomList, out Vector3d autoFront, out string autoDesc))
            {
                inDir = autoFront;
                alignSource = autoDesc;
            }
            else
            {
                DA.GetData(1, ref inDir);
                if (!inDir.IsValid || inDir.Length < 1e-6) inDir = Vector3d.YAxis;
                alignSource = "World XY (0.0°)";
            }

            CurrentModelDirection = inDir;
            CurrentAlignSource = alignSource;

            // 3. Lista de Seleção de Vistas
            var inViews = new List<string>();
            DA.GetDataList(2, inViews);

            // 4. Índice Ativo (só sobrescreve via pino se houver fio conectado; senão preserva navegação pelos botões ◄/►)
            if (Params.Input.Count > 3 && Params.Input[3].SourceCount > 0)
            {
                int inIndex = ActiveViewIndex;
                if (DA.GetData(3, ref inIndex))
                {
                    ActiveViewIndex = inIndex;
                }
            }

            // 5. Prefixo de Arquivos / Título
            string inPrefix = PresetPrefix;
            if (DA.GetData(4, ref inPrefix) && !string.IsNullOrWhiteSpace(inPrefix))
            {
                PresetPrefix = inPrefix.Trim();
            }
            string cleanPrefix = SanitizeFileName(PresetPrefix);

            // 6. Padding / Margem (aceita 0.1..0.99 para dar mais zoom e >= 1.0 para adicionar margem)
            double inPadding = PresetPadding;
            if (DA.GetData(5, ref inPadding) && !double.IsNaN(inPadding) && !double.IsInfinity(inPadding) && inPadding >= 0.1)
            {
                PresetPadding = inPadding;
            }

            // 7. Gatilho de Aplicação no Viewport
            bool inApply = AutoApplyToViewport;
            DA.GetData(6, ref inApply);
            if (_forceApply)
            {
                inApply = true;
                _forceApply = false;
            }

            // 8. Gatilho de Salvamento de Named Views
            bool inSaveNamed = AutoSaveNamedViews;
            DA.GetData(7, ref inSaveNamed);
            if (_forceSaveNamedViews)
            {
                inSaveNamed = true;
                _forceSaveNamedViews = false;
            }

            // 9. Viewport Alvo
            string inVpName = TargetViewportName;
            if (DA.GetData(8, ref inVpName) && !string.IsNullOrWhiteSpace(inVpName))
            {
                TargetViewportName = inVpName.Trim();
            }

            // 10. Projeção
            string inProj = ProjectionMode;
            if (DA.GetData(9, ref inProj) && !string.IsNullOrWhiteSpace(inProj))
            {
                ProjectionMode = inProj.Trim();
            }

            // ==========================================
            // CÁLCULO GEOMÉTRICO DAS VISTAS
            // ==========================================
            var viewDefs = BuildViewDefinitions(totalBbox, inDir, inViews, cleanPrefix, PresetPadding, ProjectionMode);
            if (viewDefs.Count == 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Nenhuma vista válida foi gerada com os critérios fornecidos.");
                ClearOutputs(DA);
                return;
            }
            GeneratedViews = viewDefs;

            // Ajusta índice ativo com wrap circular
            int safeIdx = ((ActiveViewIndex % viewDefs.Count) + viewDefs.Count) % viewDefs.Count;
            ActiveViewIndex = safeIdx;
            ActiveViewDef = viewDefs[safeIdx];

            // Padded Bounding Box (nunca encolhe abaixo de totalBbox para a câmera não entrar no modelo;
            // zoom < 1.0 é aplicado no frustum 2D preservando CameraLocation e near/far fora do edifício)
            var paddedBbox = totalBbox;
            if (PresetPadding > 1.0)
            {
                double diag = totalBbox.Diagonal.Length;
                double padDelta = (PresetPadding - 1.0) * diag * 0.5;
                paddedBbox.Inflate(padDelta);
            }
            double frustumZoomScale = PresetPadding < 1.0 ? Math.Max(0.1, PresetPadding) : 1.0;

            // ==========================================
            // APLICAÇÃO NO VIEWPORT DO RHINO
            // ==========================================
            var doc = RhinoDoc.ActiveDoc;
            RhinoView targetView = null;
            if (doc != null && doc.Views != null)
            {
                if (!string.IsNullOrWhiteSpace(TargetViewportName))
                {
                    targetView = doc.Views.Find(TargetViewportName, false);
                }
                if (targetView == null)
                {
                    targetView = doc.Views.ActiveView;
                    if (targetView == null)
                    {
                        foreach (var v in doc.Views) { if (v != null) { targetView = v; break; } }
                    }
                }
            }

            // ==========================================
            // CORTES 3D VINCULADOS À VISTA ATIVA (PLANTA / LATERAL / QUALQUER ÂNGULO)
            // ==========================================
            var rawCuts = new List<object>();
            DA.GetDataList(11, rawCuts);

            Plane activeCutPlane = Plane.Unset;
            bool hasActiveCut = false;
            if (rawCuts != null && rawCuts.Count > 0)
            {
                object cutItem = ActiveViewIndex < rawCuts.Count
                    ? rawCuts[ActiveViewIndex]
                    : (rawCuts.Count == 1 ? rawCuts[0] : null);

                Vector3d camDir = totalBbox.Center - ActiveViewDef.CameraLocation;
                if (TryParseCutPlane(cutItem, totalBbox, CurrentModelDirection, camDir, out Plane parsedCut))
                {
                    activeCutPlane = parsedCut;
                    hasActiveCut = true;
                }
            }

            if (inApply && targetView != null && targetView.ActiveViewport != null)
            {
                ApplyViewToViewport(targetView.ActiveViewport, ActiveViewDef, paddedBbox, ProjectionMode, frustumZoomScale);
                if (rawCuts != null && rawCuts.Count > 0)
                    SyncManagedClippingPlane(doc, targetView.ActiveViewport, totalBbox, hasActiveCut, activeCutPlane);
                if (doc != null && doc.Views != null && doc.Views.ActiveView != targetView)
                    doc.Views.ActiveView = targetView;
                targetView.Redraw();
                RhinoApp.Wait();
            }

            // ==========================================
            // SALVAMENTO DE NAMED VIEWS NO RHINO
            // ==========================================
            if (inSaveNamed && doc != null && targetView != null && targetView.ActiveViewport != null)
            {
                SaveAllNamedViews(doc, targetView, viewDefs, paddedBbox, ProjectionMode, ActiveViewDef, frustumZoomScale);
            }

            // ==========================================
            // SAÍDAS DO COMPONENTE
            // ==========================================
            string effectiveViewName = targetView != null ? targetView.MainViewport.Name : TargetViewportName;
            if (string.IsNullOrWhiteSpace(effectiveViewName)) effectiveViewName = "Perspective";

            DA.SetData(0, effectiveViewName);
            DA.SetData(1, ActiveViewDef.FileName);
            DA.SetData(2, ActiveViewDef.EditorialTitle);
            DA.SetDataList(3, viewDefs.Select(v => v.FileName).ToList());
            DA.SetDataList(4, viewDefs.Select(v => v.EditorialTitle).ToList());
            DA.SetDataList(5, viewDefs.Select(v => v.Id).ToList());
            DA.SetDataList(6, viewDefs.Select(v => v.CameraLocation).ToList());
            DA.SetData(7, totalBbox.Center);
            DA.SetDataList(8, viewDefs.Select(v => v.ViewPlane).ToList());
            DA.SetData(9, GenerateDataReport(viewDefs, ActiveViewDef, totalBbox, inDir, effectiveViewName));
            DA.SetData(10, hasActiveCut ? activeCutPlane : Plane.Unset);
        }

        private void ClearOutputs(IGH_DataAccess DA)
        {
            DA.SetData(0, "");
            DA.SetData(1, "");
            DA.SetData(2, "");
            DA.SetDataList(3, new List<string>());
            DA.SetDataList(4, new List<string>());
            DA.SetDataList(5, new List<string>());
            DA.SetDataList(6, new List<Point3d>());
            DA.SetData(7, Point3d.Unset);
            DA.SetDataList(8, new List<Plane>());
            DA.SetData(9, "Sem dados.");
            DA.SetData(10, Plane.Unset);
        }

        // ==========================================
        // PARSE DE CORTES 3D (PLANTA, LATERAL, QUALQUER ÂNGULO) & CLIPPING PLANE
        // ==========================================
        private const string ManagedCutUserKey = "GlauxPillViewGenCutId";

        /// <summary>
        /// Interpreta um corte 3D (Plane, Line/Curve, número Z ou texto 'none'/'Z=1.5'/'X=5'/'Y=3'/'Slice=0.5'/'Angle=45')
        /// e orienta ZAxis na mesma direção de <paramref name="cameraDirectionIntoModel"/> (convenção Rhino ClippingPlane:
        /// mantém o semi-espaço positivo +ZAxis).
        /// </summary>
        public static bool TryParseCutPlane(
            object raw,
            BoundingBox modelBbox,
            Vector3d modelFront,
            Vector3d cameraDirectionIntoModel,
            out Plane cutPlane)
            => PillViewCameraMath.TryParseCutPlane(raw, modelBbox, modelFront, cameraDirectionIntoModel, out cutPlane);

        private void SyncManagedClippingPlane(RhinoDoc doc, RhinoViewport vp, BoundingBox bbox, bool hasCut, Plane cutPlane)
        {
            if (doc?.Objects == null || vp == null) return;
            string tag = InstanceGuid.ToString();

            // Remove instâncias anteriores gerenciadas (inclusive se estiverem em layer travada/oculta)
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
                if (obj == null || obj.IsDeleted) continue;
                string objTag = obj.Attributes?.GetUserString(ManagedCutUserKey);
                if (objTag == tag || (!string.IsNullOrEmpty(objTag) && (obj.Name ?? "").StartsWith("Glaux_Cut_", StringComparison.OrdinalIgnoreCase)))
                    toDelete.Add(obj.Id);
            }
            for (int i = 0; i < toDelete.Count; i++)
            {
                doc.Objects.Show(toDelete[i], ignoreLayerMode: true);
                doc.Objects.Unlock(toDelete[i], ignoreLayerMode: true);
                doc.Objects.Delete(toDelete[i], quiet: true);
            }

            if (!hasCut || !cutPlane.IsValid) return;

            // Como o Clipping Plane do Rhino é um plano matemático infinito, deslocar sua origem ao longo de XAxis
            // (que pertence ao próprio plano) mantém o corte 100% idêntico e remove o quadrado azul/linha da frente do modelo.
            Plane widgetPlane = cutPlane;
            double size;
            if (ShowCutWidgetInRhino)
            {
                size = bbox.IsValid ? Math.Max(2.0, bbox.Diagonal.Length * 0.25) : 5.0;
            }
            else
            {
                double off = bbox.IsValid ? Math.Max(500.0, bbox.Diagonal.Length * 25.0) : 5000.0;
                Vector3d xDir = cutPlane.XAxis;
                if (!xDir.Unitize()) xDir = Vector3d.XAxis;
                widgetPlane = new Plane(cutPlane.Origin + xDir * off, cutPlane.XAxis, cutPlane.YAxis);
                size = 0.05;
            }

            var attrs = new ObjectAttributes
            {
                Name = $"Glaux_Cut_{PresetPrefix}",
                ColorSource = ObjectColorSource.ColorFromObject,
                ObjectColor = Color.FromArgb(14, 165, 233)
            };
            attrs.SetUserString(ManagedCutUserKey, tag);

            doc.Objects.AddClippingPlane(widgetPlane, size, size, new[] { vp.Id }, attrs);
        }

        public override void RemovedFromDocument(GH_Document document)
        {
            try
            {
                var doc = RhinoDoc.ActiveDoc;
                if (doc?.Objects != null)
                {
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
                        if (obj != null && !obj.IsDeleted && obj.Attributes?.GetUserString(ManagedCutUserKey) == tag)
                            toDelete.Add(obj.Id);
                    }
                    for (int i = 0; i < toDelete.Count; i++)
                    {
                        doc.Objects.Show(toDelete[i], ignoreLayerMode: true);
                        doc.Objects.Unlock(toDelete[i], ignoreLayerMode: true);
                        doc.Objects.Delete(toDelete[i], quiet: true);
                    }
                }
            }
            catch { }
            base.RemovedFromDocument(document);
        }

        // ==========================================
        // DETECÇÃO E PARSE DE EIXO / ÂNGULO DO OBJETO
        // ==========================================
        private static bool TryParseAxisDirection(object raw, out Vector3d frontDir, out double angleDeg)
        {
            frontDir = Vector3d.YAxis;
            angleDeg = 0.0;
            if (raw == null) return false;

            object unwrapped = raw;
            if (raw is IGH_Goo goo)
            {
                if (goo.CastTo(out Box bx) && bx.IsValid && bx.Plane.IsValid)
                {
                    return TryFrontFromPlane(bx.Plane, out frontDir, out angleDeg);
                }
                if (goo.CastTo(out Plane pl) && pl.IsValid)
                {
                    return TryFrontFromPlane(pl, out frontDir, out angleDeg);
                }
                if (goo.CastTo(out Vector3d vec) && vec.IsValid)
                {
                    return TryFrontFromHorizontalAxis(vec.X, vec.Y, out frontDir, out angleDeg);
                }
                if (goo.CastTo(out Line ln) && ln.IsValid)
                {
                    var d = ln.Direction;
                    return TryFrontFromHorizontalAxis(d.X, d.Y, out frontDir, out angleDeg);
                }
                if (goo.CastTo(out Curve crv) && crv != null && crv.IsValid)
                {
                    var d = crv.PointAtEnd - crv.PointAtStart;
                    if (Math.Sqrt(d.X * d.X + d.Y * d.Y) <= 1e-6) d = crv.TangentAtStart;
                    return TryFrontFromHorizontalAxis(d.X, d.Y, out frontDir, out angleDeg);
                }
                if (goo.CastTo(out double degNum) && !double.IsNaN(degNum) && !double.IsInfinity(degNum))
                {
                    angleDeg = degNum;
                    frontDir = PillViewCameraMath.FrontVectorFromAxisAngle(degNum * (Math.PI / 180.0));
                    return true;
                }
                unwrapped = goo.ScriptVariable();
            }

            if (unwrapped is Box rawBox && rawBox.IsValid && rawBox.Plane.IsValid)
                return TryFrontFromPlane(rawBox.Plane, out frontDir, out angleDeg);
            if (unwrapped is Plane rawPl && rawPl.IsValid)
                return TryFrontFromPlane(rawPl, out frontDir, out angleDeg);
            if (unwrapped is Vector3d rawVec && rawVec.IsValid)
                return TryFrontFromHorizontalAxis(rawVec.X, rawVec.Y, out frontDir, out angleDeg);
            if (unwrapped is Line rawLn && rawLn.IsValid)
                return TryFrontFromHorizontalAxis(rawLn.Direction.X, rawLn.Direction.Y, out frontDir, out angleDeg);
            if (unwrapped is double dVal && !double.IsNaN(dVal) && !double.IsInfinity(dVal))
            {
                angleDeg = dVal;
                frontDir = PillViewCameraMath.FrontVectorFromAxisAngle(dVal * (Math.PI / 180.0));
                return true;
            }
            if (unwrapped is int iVal)
            {
                angleDeg = iVal;
                frontDir = PillViewCameraMath.FrontVectorFromAxisAngle(iVal * (Math.PI / 180.0));
                return true;
            }

            string txt = (unwrapped?.ToString() ?? raw.ToString() ?? "").Trim();
            if (!string.IsNullOrEmpty(txt))
            {
                txt = txt.Replace("°", "").Replace("deg", "").Replace("DEG", "").Replace(",", ".").Trim();
                if (double.TryParse(txt, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsedDeg) &&
                    !double.IsNaN(parsedDeg) && !double.IsInfinity(parsedDeg))
                {
                    angleDeg = parsedDeg;
                    frontDir = PillViewCameraMath.FrontVectorFromAxisAngle(parsedDeg * (Math.PI / 180.0));
                    return true;
                }
            }

            return false;
        }

        private static bool TryFrontFromPlane(Plane pl, out Vector3d frontDir, out double angleDeg)
        {
            return TryFrontFromHorizontalAxis(pl.XAxis.X, pl.XAxis.Y, out frontDir, out angleDeg);
        }

        private static bool TryFrontFromHorizontalAxis(double ax, double ay, out Vector3d frontDir, out double angleDeg)
        {
            double len = Math.Sqrt(ax * ax + ay * ay);
            if (len < 1e-6)
            {
                frontDir = Vector3d.YAxis;
                angleDeg = 0.0;
                return false;
            }
            double rad = Math.Atan2(ay, ax);
            angleDeg = rad * (180.0 / Math.PI);
            frontDir = PillViewCameraMath.FrontVectorFromAxisAngle(rad);
            return true;
        }

        private static bool TryDetectGeometryAxis(List<object> geomList, out Vector3d frontDir, out string desc)
        {
            frontDir = Vector3d.YAxis;
            desc = "World XY (0.0°)";
            if (geomList == null || geomList.Count == 0) return false;

            const double snapZeroDeg = 0.25;

            // 1. Prioridade: Box orientado (GH_Box / Box) com plano rotacionado
            foreach (var item in geomList)
            {
                Box bx = Box.Unset;
                if (item is GH_Box ghb && ghb.Value.IsValid) bx = ghb.Value;
                else if (item is Box rawBx && rawBx.IsValid) bx = rawBx;

                if (bx.IsValid && bx.Plane.IsValid)
                {
                    double ax = bx.Plane.XAxis.X, ay = bx.Plane.XAxis.Y;
                    if (Math.Sqrt(ax * ax + ay * ay) > 1e-6)
                    {
                        double rad = Math.Atan2(ay, ax);
                        double deg = rad * (180.0 / Math.PI);
                        if (Math.Abs(deg) >= snapZeroDeg)
                        {
                            frontDir = PillViewCameraMath.FrontVectorFromAxisAngle(rad);
                            desc = $"Box Orientado ({deg:F1}°)";
                            return true;
                        }
                    }
                }
            }

            // 2. Extrai arestas horizontais de Breps, Meshes, Curves e Surfaces (ou pontos como fallback)
            var segments = new List<(double dx, double dy)>();
            var pts2d = new List<HeatmapPt2>();

            void AddCurveSegments(Curve crv)
            {
                if (crv == null || !crv.IsValid) return;
                if (crv.TryGetPolyline(out Polyline pl) && pl != null && pl.Count >= 2)
                {
                    for (int i = 0; i < pl.Count - 1; i++)
                        segments.Add((pl[i + 1].X - pl[i].X, pl[i + 1].Y - pl[i].Y));
                    return;
                }
                if (crv.IsLinear())
                {
                    var p0 = crv.PointAtStart;
                    var p1 = crv.PointAtEnd;
                    segments.Add((p1.X - p0.X, p1.Y - p0.Y));
                    return;
                }
                var pStart = crv.PointAtStart;
                var pEnd = crv.PointAtEnd;
                double dSq = (pEnd.X - pStart.X) * (pEnd.X - pStart.X) + (pEnd.Y - pStart.Y) * (pEnd.Y - pStart.Y);
                if (dSq > 1e-8)
                    segments.Add((pEnd.X - pStart.X, pEnd.Y - pStart.Y));
            }

            void AddBrepSegments(Brep brep)
            {
                if (brep == null || !brep.IsValid || brep.Edges == null) return;
                int n = brep.Edges.Count;
                int step = n > 2000 ? Math.Max(1, n / 2000) : 1;
                for (int i = 0; i < n; i += step)
                    AddCurveSegments(brep.Edges[i]);
            }

            void AddMeshSegments(Mesh mesh)
            {
                if (mesh == null || !mesh.IsValid) return;
                var te = mesh.TopologyEdges;
                if (te != null && te.Count > 0)
                {
                    int n = te.Count;
                    int step = n > 3000 ? Math.Max(1, n / 3000) : 1;
                    for (int i = 0; i < n; i += step)
                    {
                        var ln = te.EdgeLine(i);
                        segments.Add((ln.ToX - ln.FromX, ln.ToY - ln.FromY));
                    }
                }
            }

            foreach (var item in geomList)
            {
                if (item == null) continue;
                object geomObj = item;
                if (item is IGH_Goo goo)
                {
                    if (goo is GH_Brep gb && gb.Value != null) { AddBrepSegments(gb.Value); continue; }
                    if (goo is GH_Mesh gm && gm.Value != null) { AddMeshSegments(gm.Value); continue; }
                    if (goo is GH_Curve gc && gc.Value != null) { AddCurveSegments(gc.Value); continue; }
                    if (goo is GH_Surface gs && gs.Value != null) { AddBrepSegments(gs.Value); continue; }
                    if (goo is GH_Point gp && gp.Value.IsValid) { pts2d.Add(new HeatmapPt2(gp.Value.X, gp.Value.Y)); continue; }
                    geomObj = goo.ScriptVariable();
                }

                if (geomObj is Brep b) AddBrepSegments(b);
                else if (geomObj is Mesh m) AddMeshSegments(m);
                else if (geomObj is Curve c) AddCurveSegments(c);
                else if (geomObj is Extrusion ext) AddBrepSegments(ext.ToBrep());
                else if (geomObj is Surface srf) AddBrepSegments(srf.ToBrep());
                else if (geomObj is Point3d pt && pt.IsValid) pts2d.Add(new HeatmapPt2(pt.X, pt.Y));
            }

            double detectedRad = 0.0;
            if (segments.Count >= 2)
            {
                detectedRad = PillViewCameraMath.DetectDominantAxisAngleFromSegments(segments);
            }
            else if (pts2d.Count >= 4)
            {
                detectedRad = SpatialHeatmapMask.DetectDominantAxisAngle(pts2d);
            }

            double detectedDeg = detectedRad * (180.0 / Math.PI);
            frontDir = PillViewCameraMath.FrontVectorFromAxisAngle(detectedRad);
            desc = Math.Abs(detectedRad) > 1e-6
                ? $"Auto-Detectado ({detectedDeg:F1}°)"
                : "Auto-Detectado (0.0° · World XY)";
            return true;
        }

        // ==========================================
        // MOTOR MATEMÁTICO DE CÁLCULO DE CÂMERAS
        // ==========================================
        private List<ViewDefinition> BuildViewDefinitions(
            BoundingBox bbox,
            Vector3d modelDir,
            List<string> requestedViews,
            string prefix,
            double padding,
            string projMode)
        {
            Point3d target = bbox.Center;
            double diag = bbox.Diagonal.Length;
            if (diag < 1e-4) diag = 1.0;
            double camDist = diag * 2.5 * Math.Max(1.0, padding);

            // Sistema de Coordenadas do Modelo (Plano XY)
            Vector3d dirXY = new Vector3d(modelDir.X, modelDir.Y, 0.0);
            if (dirXY.Length < 1e-6) dirXY = Vector3d.YAxis;
            dirXY.Unitize();

            Vector3d uF = dirXY;                          // Frente
            Vector3d uZ = Vector3d.ZAxis;                 // Vertical Z
            Vector3d uR = Vector3d.CrossProduct(uF, uZ);  // Direita
            uR.Unitize();
            Vector3d uB = -uF;                            // Fundo / Posterior
            Vector3d uL = -uR;                            // Esquerda

            // Vetores Isométricos Canônicos (Azimutes 45° a partir das faces, Elevação 35.264° = arcsin(1/√3))
            // cos(35.264°) = √(2/3), sin(35.264°) = 1/√3.
            // Direção NE = (uR + uF + uZ) / √3
            Vector3d vIsoNE = (uR + uF + uZ); vIsoNE.Unitize();
            Vector3d vIsoNW = (uL + uF + uZ); vIsoNW.Unitize();
            Vector3d vIsoSE = (uR + uB + uZ); vIsoSE.Unitize();
            Vector3d vIsoSW = (uL + uB + uZ); vIsoSW.Unitize();

            // Biblioteca Canônica de Vistas (11 Vistas)
            var catalog = new List<ViewDefinition>
            {
                // 1. Isométricas
                CreateDef("Isometric_NE", "Isometric NE", $"{prefix}_Isometric_NE", $"Vista Isométrica NE — {prefix}", target, vIsoNE, uZ, camDist, true, 45.0, 35.264),
                CreateDef("Isometric_NW", "Isometric NW", $"{prefix}_Isometric_NW", $"Vista Isométrica NW — {prefix}", target, vIsoNW, uZ, camDist, true, 135.0, 35.264),
                CreateDef("Isometric_SE", "Isometric SE", $"{prefix}_Isometric_SE", $"Vista Isométrica SE — {prefix}", target, vIsoSE, uZ, camDist, true, 315.0, 35.264),
                CreateDef("Isometric_SW", "Isometric SW", $"{prefix}_Isometric_SW", $"Vista Isométrica SW — {prefix}", target, vIsoSW, uZ, camDist, true, 225.0, 35.264),

                // 2. Ortogonais
                // Frente: câmera fica em frente ao modelo (+uF) olhando para o centro (-uF)
                CreateDef("Front", "Front", $"{prefix}_Front", $"Fachada Frontal — {prefix}", target, uF, uZ, camDist, true, 90.0, 0.0),
                // Fundo: câmera fica atrás (+uB) olhando para o centro
                CreateDef("Back", "Back", $"{prefix}_Back", $"Fachada Posterior — {prefix}", target, uB, uZ, camDist, true, 270.0, 0.0),
                // Esquerda: câmera fica à esquerda (+uL) olhando para o centro
                CreateDef("Left", "Left", $"{prefix}_Left", $"Elevação Lateral Esquerda — {prefix}", target, uL, uZ, camDist, true, 180.0, 0.0),
                // Direita: câmera fica à direita (+uR) olhando para o centro
                CreateDef("Right", "Right", $"{prefix}_Right", $"Elevação Lateral Direita — {prefix}", target, uR, uZ, camDist, true, 0.0, 0.0),
                // Topo: câmera fica acima (+uZ), Up é a frente (+uF)
                CreateDef("Top", "Top", $"{prefix}_Top", $"Vista Superior (Planta) — {prefix}", target, uZ, uF, camDist, true, 0.0, 90.0),
                // Fundo Inferior: câmera fica abaixo (-uZ), Up é -uF
                CreateDef("Bottom", "Bottom", $"{prefix}_Bottom", $"Vista Inferior — {prefix}", target, -uZ, -uF, camDist, true, 0.0, -90.0),

                // 3. Perspectiva 3D
                CreateDef("Perspective", "Perspective 3D", $"{prefix}_Perspective_3D", $"Perspectiva 3D — {prefix}", target, (uR * 0.85 + uF * 0.85 + uZ * 0.65), uZ, camDist, false, 45.0, 30.0)
            };

            // Filtragem baseada nas entradas do usuário
            if (requestedViews == null || requestedViews.Count == 0 || requestedViews.Any(s => string.IsNullOrWhiteSpace(s) || s.Trim().Equals("All", StringComparison.OrdinalIgnoreCase) || s.Trim().Equals("Todas", StringComparison.OrdinalIgnoreCase)))
            {
                return catalog;
            }

            var selected = new List<ViewDefinition>();
            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddCustomOrClone(ViewDefinition proto, string rawLabel, bool isFromGroup)
            {
                if (isFromGroup)
                {
                    if (usedIds.Add(proto.Id)) selected.Add(proto);
                    return;
                }

                string trimmed = (rawLabel ?? "").Trim();
                bool isPlainCanonical = IsPlainCanonicalLabel(trimmed, proto.Id);

                string desiredId = proto.Id;
                string desiredDisplay = proto.DisplayName;
                string desiredFile = proto.FileName;
                string desiredTitle = proto.EditorialTitle;

                if (!isPlainCanonical && !string.IsNullOrEmpty(trimmed))
                {
                    string safeSuffix = SanitizeViewId(trimmed);
                    desiredId = string.IsNullOrEmpty(safeSuffix) ? proto.Id : safeSuffix;
                    desiredDisplay = trimmed;
                    desiredFile = $"{prefix}_{desiredId}";
                    desiredTitle = $"{trimmed} — {prefix}";
                }

                if (!usedIds.Add(desiredId))
                {
                    int n = 2;
                    while (!usedIds.Add($"{desiredId}_{n}")) n++;
                    desiredId = $"{desiredId}_{n}";
                    desiredDisplay = $"{desiredDisplay} {n}";
                    desiredFile = $"{prefix}_{desiredId}";
                    desiredTitle = $"{desiredDisplay} — {prefix}";
                }

                selected.Add(CloneViewDef(proto, desiredId, desiredDisplay, desiredFile, desiredTitle));
            }

            foreach (var req in requestedViews)
            {
                if (string.IsNullOrWhiteSpace(req)) continue;
                string cleanReq = req.Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");

                if (cleanReq.Contains("alliso") || cleanReq == "isometric" || cleanReq == "isometrics" || cleanReq == "isometrica" || cleanReq == "isométrica" || cleanReq == "isometricas" || cleanReq == "isométricas" || cleanReq == "axonometric")
                {
                    foreach (var c in catalog.Where(c => c.Id.StartsWith("Isometric")))
                        AddCustomOrClone(c, c.DisplayName, isFromGroup: true);
                }
                else if (cleanReq.Contains("allortho") || cleanReq == "orthogonal" || cleanReq == "elevations" || cleanReq == "fachadas")
                {
                    foreach (var c in catalog.Where(c => c.Id == "Front" || c.Id == "Back" || c.Id == "Left" || c.Id == "Right" || c.Id == "Top" || c.Id == "Bottom"))
                        AddCustomOrClone(c, c.DisplayName, isFromGroup: true);
                }
                else if (cleanReq.Contains("isone") || ((cleanReq.Contains("iso") || cleanReq.Contains("axo")) && cleanReq.Contains("ne")) || cleanReq.Contains("nordeste") || cleanReq == "ne")
                {
                    AddCustomOrClone(catalog.First(c => c.Id == "Isometric_NE"), req, isFromGroup: false);
                }
                else if (cleanReq.Contains("isonw") || ((cleanReq.Contains("iso") || cleanReq.Contains("axo")) && cleanReq.Contains("nw")) || cleanReq.Contains("noroeste") || cleanReq == "nw")
                {
                    AddCustomOrClone(catalog.First(c => c.Id == "Isometric_NW"), req, isFromGroup: false);
                }
                else if (cleanReq.Contains("isose") || ((cleanReq.Contains("iso") || cleanReq.Contains("axo")) && cleanReq.Contains("se")) || cleanReq.Contains("sudeste") || cleanReq == "se")
                {
                    AddCustomOrClone(catalog.First(c => c.Id == "Isometric_SE"), req, isFromGroup: false);
                }
                else if (cleanReq.Contains("isosw") || ((cleanReq.Contains("iso") || cleanReq.Contains("axo")) && cleanReq.Contains("sw")) || cleanReq.Contains("sudoeste") || cleanReq == "sw")
                {
                    AddCustomOrClone(catalog.First(c => c.Id == "Isometric_SW"), req, isFromGroup: false);
                }
                else if (cleanReq.Contains("front") || cleanReq.Contains("frente") || cleanReq.Contains("frontal") || cleanReq.Contains("fachada"))
                {
                    AddCustomOrClone(catalog.First(c => c.Id == "Front"), req, isFromGroup: false);
                }
                else if (cleanReq.Contains("back") || cleanReq.Contains("posterior") || cleanReq.Contains("fundo") || cleanReq.Contains("costas") || cleanReq.Contains("traseira"))
                {
                    AddCustomOrClone(catalog.First(c => c.Id == "Back"), req, isFromGroup: false);
                }
                else if (cleanReq.Contains("left") || cleanReq.Contains("esquerda"))
                {
                    AddCustomOrClone(catalog.First(c => c.Id == "Left"), req, isFromGroup: false);
                }
                else if (cleanReq.Contains("right") || cleanReq.Contains("direita"))
                {
                    AddCustomOrClone(catalog.First(c => c.Id == "Right"), req, isFromGroup: false);
                }
                else if (cleanReq.Contains("top") || cleanReq.Contains("topo") || cleanReq.Contains("planta") || cleanReq.Contains("superior"))
                {
                    AddCustomOrClone(catalog.First(c => c.Id == "Top"), req, isFromGroup: false);
                }
                else if (cleanReq.Contains("bottom") || cleanReq.Contains("inferior"))
                {
                    AddCustomOrClone(catalog.First(c => c.Id == "Bottom"), req, isFromGroup: false);
                }
                else if (cleanReq.Contains("persp") || cleanReq.Contains("perspectiva"))
                {
                    AddCustomOrClone(catalog.First(c => c.Id == "Perspective"), req, isFromGroup: false);
                }
            }

            return selected.Count > 0 ? selected : catalog;
        }

        private static bool IsPlainCanonicalLabel(string raw, string protoId)
        {
            string norm = (raw ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");
            return norm == protoId.ToLowerInvariant().Replace("_", "") ||
                   norm == "top" || norm == "topo" || norm == "planta" || norm == "superior" ||
                   norm == "front" || norm == "frente" || norm == "frontal" ||
                   norm == "back" || norm == "posterior" || norm == "fundo" ||
                   norm == "left" || norm == "esquerda" ||
                   norm == "right" || norm == "direita" ||
                   norm == "bottom" || norm == "inferior" ||
                   norm == "perspective" || norm == "perspectiva" || norm == "persp" ||
                   norm == "ne" || norm == "nw" || norm == "se" || norm == "sw";
        }

        private static string SanitizeViewId(string text)
        {
            var sb = new StringBuilder();
            bool prevUnderscore = false;
            foreach (char ch in (text ?? "").Trim())
            {
                if (char.IsLetterOrDigit(ch)) { sb.Append(ch); prevUnderscore = false; }
                else if (!prevUnderscore && sb.Length > 0) { sb.Append('_'); prevUnderscore = true; }
            }
            return sb.ToString().Trim('_');
        }

        private static ViewDefinition CloneViewDef(ViewDefinition proto, string id, string displayName, string fileName, string title)
        {
            return new ViewDefinition
            {
                Id = id,
                DisplayName = displayName,
                FileName = fileName,
                EditorialTitle = title,
                Target = proto.Target,
                CameraLocation = proto.CameraLocation,
                CameraUp = proto.CameraUp,
                DirectionToCamera = proto.DirectionToCamera,
                IsParallel = proto.IsParallel,
                ViewPlane = proto.ViewPlane,
                AzimuthDeg = proto.AzimuthDeg,
                ElevationDeg = proto.ElevationDeg
            };
        }

        private ViewDefinition CreateDef(
            string id,
            string displayName,
            string fileName,
            string editorialTitle,
            Point3d target,
            Vector3d dirToCam,
            Vector3d up,
            double dist,
            bool isParallel,
            double azDeg,
            double elDeg)
        {
            dirToCam.Unitize();
            up.Unitize();

            Point3d camPos = target + (dirToCam * dist);

            // Plane: Origem no target, normal Z apontando para a câmera, Y no up
            Vector3d planeX = Vector3d.CrossProduct(up, dirToCam);
            planeX.Unitize();
            Vector3d planeY = Vector3d.CrossProduct(dirToCam, planeX);
            planeY.Unitize();
            Plane plane = new Plane(target, planeX, planeY);

            return new ViewDefinition
            {
                Id = id,
                DisplayName = displayName,
                FileName = fileName,
                EditorialTitle = editorialTitle,
                Target = target,
                CameraLocation = camPos,
                CameraUp = planeY,
                DirectionToCamera = dirToCam,
                IsParallel = isParallel,
                ViewPlane = plane,
                AzimuthDeg = azDeg,
                ElevationDeg = elDeg
            };
        }

        private void ApplyViewToViewport(
            RhinoViewport vp,
            ViewDefinition def,
            BoundingBox paddedBbox,
            string projMode,
            double frustumZoomScale = 1.0)
        {
            if (vp == null || def == null) return;

            bool isParallel = def.IsParallel;
            if (projMode.Equals("Parallel", StringComparison.OrdinalIgnoreCase)) isParallel = true;
            else if (projMode.Equals("Perspective", StringComparison.OrdinalIgnoreCase)) isParallel = false;

            // 1. Base ortonormal exata da câmera alvo (zero dependência da vista anterior!)
            PillViewCameraMath.ComputeOrthonormalCameraFrame(
                def.Target - def.CameraLocation,
                -def.DirectionToCamera,
                def.CameraUp,
                out Vector3d camX,
                out Vector3d camUp,
                out Vector3d camDir);

            double targetDist = Math.Max(1.0, def.CameraLocation.DistanceTo(def.Target));

            // 2. Destrava projeção e aplica um ViewportInfo construído do zero (stateless)
            vp.LockedProjection = false;
            bool applied = false;
            try
            {
                using (var vi = new ViewportInfo())
                {
                    vi.UnlockCamera();
                    vi.UnlockFrustumSymmetry();
                    vi.IsCameraLocationLocked = false;
                    vi.IsCameraDirectionLocked = false;
                    vi.IsCameraUpLocked = false;

                    Rectangle bounds = vp.Bounds;
                    if (bounds.Width > 0 && bounds.Height > 0)
                        vi.SetScreenPort(bounds);

                    Vector3d safeInitUp = PillViewCameraMath.ComputeSafeIntermediateUp(vi.CameraDirection, camDir, camX);

                    vi.SetCameraLocation(def.CameraLocation);
                    vi.SetCameraUp(safeInitUp);
                    vi.SetCameraDirection(camDir);
                    vi.SetCameraUp(camUp);
                    vi.TargetPoint = def.Target;

                    if (isParallel)
                        vi.ChangeToParallelProjection(true);
                    else
                        vi.ChangeToPerspectiveProjection(targetDist, true, 50.0);

                    if (bounds.Width > 0 && bounds.Height > 0)
                        vi.FrustumAspect = (double)bounds.Width / bounds.Height;

                    if (vi.IsValidCamera && vi.IsValidFrustum)
                        applied = vp.SetViewProjection(vi, true);
                }
            }
            catch
            {
                applied = false;
            }

            bool NeedsOrientationFix()
            {
                Vector3d dNow = vp.CameraDirection;
                Vector3d uNow = vp.CameraUp;
                if (!dNow.Unitize() || !uNow.Unitize()) return true;
                return Vector3d.Multiply(dNow, camDir) < 0.999
                    || Vector3d.Multiply(uNow, camUp) < 0.999
                    || vp.IsParallelProjection != isParallel;
            }

            // 3. Verificação / fallback direto com SetToPlanView (paralela) + pivô ortogonal de 2 passos
            if (!applied || NeedsOrientationFix())
            {
                if (isParallel)
                    vp.ChangeToParallelProjection(true);
                else
                    vp.ChangeToPerspectiveProjection(targetDist, true, 50.0);

                if (isParallel)
                    vp.SetToPlanView(def.Target, camX, camUp, false);

                if (NeedsOrientationFix())
                {
                    Vector3d safeUp = PillViewCameraMath.ComputeSafeIntermediateUp(vp.CameraDirection, camDir, camX);
                    vp.CameraUp = safeUp;
                    vp.SetCameraDirection(camDir, false);
                    vp.SetCameraLocation(def.CameraLocation, false);
                    vp.SetCameraTarget(def.Target, false);
                    vp.CameraUp = camUp;
                }
            }

            // 4. Enquadra o Bounding Box e garante que o eixo/roll permaneceu exato
            vp.ZoomBoundingBox(paddedBbox);

            if (NeedsOrientationFix())
            {
                Vector3d safeUp = PillViewCameraMath.ComputeSafeIntermediateUp(vp.CameraDirection, camDir, camX);
                vp.CameraUp = safeUp;
                vp.SetCameraDirection(camDir, false);
                vp.CameraUp = camUp;
                vp.ZoomBoundingBox(paddedBbox);
            }

            // 5. Quando Padding < 1.0, aplica zoom ótico apenas no frustum 2D (left/right/bottom/top),
            //    mantendo a posição da câmera e os planos near/far fora de todo o edifício (sem cortar pavimentos!)
            if (frustumZoomScale < 0.9999 && frustumZoomScale >= 0.1)
            {
                using (var vi = new ViewportInfo(vp))
                {
                    if (vi.GetFrustum(out double left, out double right, out double bottom, out double top, out double near, out double far))
                    {
                        double cx = (left + right) * 0.5;
                        double cy = (bottom + top) * 0.5;
                        double hx = (right - left) * 0.5 * frustumZoomScale;
                        double hy = (top - bottom) * 0.5 * frustumZoomScale;
                        if (vi.SetFrustum(cx - hx, cx + hx, cy - hy, cy + hy, near, far))
                            vp.SetViewProjection(vi, true);
                    }
                }
            }
        }

        private void SaveAllNamedViews(
            RhinoDoc doc,
            RhinoView targetView,
            List<ViewDefinition> defs,
            BoundingBox paddedBbox,
            string projMode,
            ViewDefinition activeDef,
            double frustumZoomScale = 1.0)
        {
            if (doc == null || targetView == null || defs == null) return;
            var vp = targetView.ActiveViewport;
            if (vp == null) return;

            foreach (var def in defs)
            {
                ApplyViewToViewport(vp, def, paddedBbox, projMode, frustumZoomScale);

                var vi = new ViewInfo(vp)
                {
                    Name = def.FileName
                };

                int existingIdx = doc.NamedViews.FindByName(def.FileName);
                if (existingIdx >= 0)
                {
                    doc.NamedViews.Delete(existingIdx);
                }
                doc.NamedViews.Add(vi);
            }

            // Restaura a vista ativa selecionada no viewport
            ApplyViewToViewport(vp, activeDef, paddedBbox, projMode, frustumZoomScale);
            targetView.Redraw();
        }

        private string GenerateDataReport(
            List<ViewDefinition> views,
            ViewDefinition active,
            BoundingBox bbox,
            Vector3d dir,
            string vpName)
        {
            var sb = new StringBuilder();
            sb.AppendLine("╔══════════════════════════════════════════════════════════════════════════╗");
            sb.AppendLine("║                GLAUX TOOLS — PILL VIEW GENERATOR REPORT                  ║");
            sb.AppendLine("╚══════════════════════════════════════════════════════════════════════════╝");
            sb.AppendLine($"• Viewport Alvo: {vpName}");
            sb.AppendLine($"• Vista Ativa:   {active.DisplayName} ({active.Id})");
            sb.AppendLine($"• Arquivo Ativo: {active.FileName}.png");
            sb.AppendLine($"• Título Ativo:  {active.EditorialTitle}");
            sb.AppendLine($"• Bounding Box:  Min({bbox.Min.X:F1}, {bbox.Min.Y:F1}, {bbox.Min.Z:F1}) -> Max({bbox.Max.X:F1}, {bbox.Max.Y:F1}, {bbox.Max.Z:F1})");
            sb.AppendLine($"• Diagonal:      {bbox.Diagonal.Length:F2} m  |  Centro: ({bbox.Center.X:F2}, {bbox.Center.Y:F2}, {bbox.Center.Z:F2})");
            sb.AppendLine($"• Orientação:    ({dir.X:F2}, {dir.Y:F2}, {dir.Z:F2})  [{CurrentAlignSource}]");
            sb.AppendLine($"• Total Vistas:  {views.Count}");
            sb.AppendLine();
            sb.AppendLine("────────────────────────────────────────────────────────────────────────────");
            sb.AppendLine(string.Format("{0,-4} | {1,-14} | {2,-6} | {3,-7} | {4,-24}", "#", "Vista", "Azim.", "Elev.", "Nome do Arquivo"));
            sb.AppendLine("────────────────────────────────────────────────────────────────────────────");

            for (int i = 0; i < views.Count; i++)
            {
                var v = views[i];
                string marker = (v.Id == active.Id) ? "►" : " ";
                sb.AppendLine(string.Format("{0} {1,-2} | {2,-14} | {3,5:F0}° | {4,5:F1}° | {5,-24}",
                    marker, i + 1, v.DisplayName, v.AzimuthDeg, v.ElevationDeg, v.FileName));
            }
            sb.AppendLine("────────────────────────────────────────────────────────────────────────────");
            return sb.ToString();
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Model";
            string clean = name.Trim();
            foreach (char c in System.IO.Path.GetInvalidFileNameChars())
            {
                clean = clean.Replace(c, '_');
            }
            return clean.Replace(" ", "_");
        }

        // ==========================================
        // COMANDOS INTERATIVOS
        // ==========================================
        public void StepView(int delta)
        {
            if (GeneratedViews == null || GeneratedViews.Count == 0) return;
            ActiveViewIndex = ((ActiveViewIndex + delta % GeneratedViews.Count) + GeneratedViews.Count) % GeneratedViews.Count;
            _forceApply = true;
            ExpireSolution(true);
        }

        public void TriggerApply()
        {
            _forceApply = true;
            ExpireSolution(true);
        }

        public void TriggerSaveNamedViews()
        {
            _forceSaveNamedViews = true;
            ExpireSolution(true);
        }

        // ==========================================
        // SERIALIZAÇÃO (PERSISTÊNCIA .GH)
        // ==========================================
        public override bool Write(GH_IWriter writer)
        {
            writer.SetInt32("ActiveViewIndex", ActiveViewIndex);
            writer.SetString("PresetPrefix", PresetPrefix);
            writer.SetDouble("PresetPadding", PresetPadding);
            writer.SetBoolean("AutoApplyToViewport", AutoApplyToViewport);
            writer.SetBoolean("AutoSaveNamedViews", AutoSaveNamedViews);
            writer.SetString("TargetViewportName", TargetViewportName);
            writer.SetString("ProjectionMode", ProjectionMode);
            writer.SetBoolean("AutoAlignToGeometry", AutoAlignToGeometry);
            writer.SetBoolean("ShowPreviewGuides", ShowPreviewGuides);
            writer.SetBoolean("ShowCutWidgetInRhino", ShowCutWidgetInRhino);
            return base.Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            if (reader.ItemExists("ActiveViewIndex")) ActiveViewIndex = reader.GetInt32("ActiveViewIndex");
            if (reader.ItemExists("PresetPrefix")) PresetPrefix = reader.GetString("PresetPrefix");
            if (reader.ItemExists("PresetPadding")) PresetPadding = reader.GetDouble("PresetPadding");
            if (reader.ItemExists("AutoApplyToViewport")) AutoApplyToViewport = reader.GetBoolean("AutoApplyToViewport");
            if (reader.ItemExists("AutoSaveNamedViews")) AutoSaveNamedViews = reader.GetBoolean("AutoSaveNamedViews");
            if (reader.ItemExists("TargetViewportName")) TargetViewportName = reader.GetString("TargetViewportName");
            if (reader.ItemExists("ProjectionMode")) ProjectionMode = reader.GetString("ProjectionMode");
            if (reader.ItemExists("AutoAlignToGeometry")) AutoAlignToGeometry = reader.GetBoolean("AutoAlignToGeometry");
            if (reader.ItemExists("ShowPreviewGuides")) ShowPreviewGuides = reader.GetBoolean("ShowPreviewGuides");
            if (reader.ItemExists("ShowCutWidgetInRhino")) ShowCutWidgetInRhino = reader.GetBoolean("ShowCutWidgetInRhino");
            return base.Read(reader);
        }

        // ==========================================
        // MENU DE CONTEXTO (RIGHT-CLICK)
        // ==========================================
        protected override void AppendAdditionalComponentMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalComponentMenuItems(menu);
            Menu_AppendSeparator(menu);

            // Ações Manuais
            Menu_AppendItem(menu, "🎯 Aplicar Vista Ativa ao Viewport", (s, e) => TriggerApply(), GlauxToolsIcons.PillViewGenerator);
            Menu_AppendItem(menu, "📷 Salvar Todas as Vistas como Named Views", (s, e) => TriggerSaveNamedViews(), GlauxToolsIcons.PillViewGenerator);
            Menu_AppendSeparator(menu);

            // Toggles
            var mApply = Menu_AppendItem(menu, "Auto-Aplicar no Viewport", (s, e) =>
            {
                AutoApplyToViewport = !AutoApplyToViewport;
                ExpireSolution(true);
            });
            mApply.Checked = AutoApplyToViewport;

            var mSave = Menu_AppendItem(menu, "Auto-Salvar Named Views no Rhino", (s, e) =>
            {
                AutoSaveNamedViews = !AutoSaveNamedViews;
                ExpireSolution(true);
            });
            mSave.Checked = AutoSaveNamedViews;

            var mAlign = Menu_AppendItem(menu, "Auto-Alinhar ao Ângulo do Objeto", (s, e) =>
            {
                RecordUndoEvent("Toggle AutoAlignToGeometry");
                AutoAlignToGeometry = !AutoAlignToGeometry;
                ExpireSolution(true);
            });
            mAlign.Checked = AutoAlignToGeometry;

            var mGuides = Menu_AppendItem(menu, "Exibir Planos/Guias no Viewport", (s, e) =>
            {
                RecordUndoEvent("Toggle ShowPreviewGuides");
                ShowPreviewGuides = !ShowPreviewGuides;
                ExpirePreview(true);
            });
            mGuides.Checked = ShowPreviewGuides;

            var mClipWidget = Menu_AppendItem(menu, "Exibir Ícone do Clipping Plane no Rhino", (s, e) =>
            {
                RecordUndoEvent("Toggle ShowCutWidgetInRhino");
                ShowCutWidgetInRhino = !ShowCutWidgetInRhino;
                _forceApply = true;
                ExpireSolution(true);
            });
            mClipWidget.Checked = ShowCutWidgetInRhino;

            Menu_AppendSeparator(menu);

            // Seletor de Vistas Rápidas
            if (GeneratedViews != null && GeneratedViews.Count > 0)
            {
                var viewMenu = Menu_AppendItem(menu, $"Selecionar Vista ({GeneratedViews.Count} Vistas)");
                for (int i = 0; i < GeneratedViews.Count; i++)
                {
                    int idx = i;
                    var def = GeneratedViews[i];
                    var item = Menu_AppendItem(viewMenu.DropDown, $"#{i + 1} - {def.DisplayName}", (s, e) =>
                    {
                        ActiveViewIndex = idx;
                        _forceApply = true;
                        ExpireSolution(true);
                    });
                    item.Checked = (i == ActiveViewIndex);
                }
            }
        }
    }

    /// <summary>
    /// Modelo de dados estruturado para cada definição de vista gerada.
    /// </summary>
    public class ViewDefinition
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string FileName { get; set; }
        public string EditorialTitle { get; set; }
        public Point3d Target { get; set; }
        public Point3d CameraLocation { get; set; }
        public Vector3d CameraUp { get; set; }
        public Vector3d DirectionToCamera { get; set; }
        public bool IsParallel { get; set; }
        public Plane ViewPlane { get; set; }
        public double AzimuthDeg { get; set; }
        public double ElevationDeg { get; set; }
    }

    /// <summary>
    /// Atributos visuais customizados para o Pill View Generator.
    /// Renderiza uma cápsula de controle na base do componente com botões interativos
    /// para navegação de vistas [◄] [►], aplicação [Apply] e gravação [Save Views].
    /// </summary>
    public class PillViewGenerator_Attributes : GH_ComponentAttributes
    {
        private const float CONTROL_BAR_HEIGHT = 44f;
        private const float MIN_WIDTH = 180f;

        private RectangleF m_btnPrevRect;
        private RectangleF m_btnNextRect;
        private RectangleF m_btnApplyRect;
        private RectangleF m_btnSaveRect;

        public PillViewGenerator_Attributes(PillViewGenerator_Component owner) : base(owner)
        {
        }

        protected override void Layout()
        {
            base.Layout();

            RectangleF b = Bounds;
            b.Width = Math.Max(b.Width, MIN_WIDTH);
            float oldRight = Bounds.Right;
            b.Height += CONTROL_BAR_HEIGHT;
            Bounds = b;

            // Alinha saídas caso a largura tenha expandido
            float deltaX = Bounds.Right - oldRight;
            if (Math.Abs(deltaX) > 0.5f && Owner.Params?.Output != null)
            {
                foreach (var p in Owner.Params.Output)
                {
                    if (p.Attributes != null)
                    {
                        var pb = p.Attributes.Bounds;
                        pb.X += deltaX;
                        p.Attributes.Bounds = pb;
                        var piv = p.Attributes.Pivot;
                        piv.X += deltaX;
                        p.Attributes.Pivot = piv;
                    }
                }
            }

            // Geometria dos Botões de Controle na Barra Inferior
            float barY = Bounds.Bottom - CONTROL_BAR_HEIGHT + 3f;
            float barW = Bounds.Width - 10f;
            float barX = Bounds.X + 5f;

            // Linha Superior da Barra: [ ◄ ] [ Nome da Vista ] [ ► ]
            float row1Y = barY + 2f;
            float btnW = 24f;
            float btnH = 17f;

            m_btnPrevRect = new RectangleF(barX + 2f, row1Y, btnW, btnH);
            m_btnNextRect = new RectangleF(barX + barW - btnW - 2f, row1Y, btnW, btnH);

            // Linha Inferior da Barra: [ Apply View ] [ 📷 Save Views ]
            float row2Y = barY + 21f;
            float halfBtnW = (barW - 6f) / 2f;
            m_btnApplyRect = new RectangleF(barX + 2f, row2Y, halfBtnW, 18f);
            m_btnSaveRect = new RectangleF(barX + 4f + halfBtnW, row2Y, halfBtnW, 18f);
        }

        protected override void Render(GH_Canvas canvas, Graphics graphics, GH_CanvasChannel channel)
        {
            if (channel == GH_CanvasChannel.Objects)
            {
                var savedPivot = Pivot;
                Pivot = new PointF(Bounds.X + Bounds.Width / 2f, savedPivot.Y);
                base.Render(canvas, graphics, channel);
                Pivot = savedPivot;

                var comp = Owner as PillViewGenerator_Component;
                if (comp == null) return;

                RectangleF b = Bounds;
                RectangleF barRect = new RectangleF(b.X + 4f, b.Bottom - CONTROL_BAR_HEIGHT + 2f, b.Width - 8f, CONTROL_BAR_HEIGHT - 4f);

                // 1. Fundo da Cápsula Inferior (Dark Slate com Gradiente Suave)
                using (var path = CreateRoundedRectangle(barRect, 5f))
                using (var bgBrush = new LinearGradientBrush(barRect, Color.FromArgb(30, 41, 59), Color.FromArgb(15, 23, 42), LinearGradientMode.Vertical))
                using (var borderPen = new Pen(Color.FromArgb(51, 65, 85), 1.0f))
                {
                    graphics.FillPath(bgBrush, path);
                    graphics.DrawPath(borderPen, path);
                }

                // 2. Linha 1: Botão [ ◄ ], Badge da Vista Ativa, Botão [ ► ]
                DrawMiniButton(graphics, m_btnPrevRect, "◄", Color.FromArgb(71, 85, 105), Color.White);
                DrawMiniButton(graphics, m_btnNextRect, "►", Color.FromArgb(71, 85, 105), Color.White);

                // Badge Central: Nome da Vista Ativa
                float badgeX = m_btnPrevRect.Right + 3f;
                float badgeW = m_btnNextRect.Left - badgeX - 3f;
                RectangleF badgeRect = new RectangleF(badgeX, m_btnPrevRect.Y, badgeW, m_btnPrevRect.Height);

                string viewText = comp.ActiveViewDef != null ? comp.ActiveViewDef.DisplayName : "Sem Vistas";
                int totalCount = comp.GeneratedViews?.Count ?? 0;
                string viewSummary = $"{viewText} ({comp.ActiveViewIndex + 1}/{totalCount})";

                using (var badgePath = CreateRoundedRectangle(badgeRect, 3f))
                using (var badgeBrush = new SolidBrush(Color.FromArgb(14, 165, 233))) // Cyan
                using (var textFont = new System.Drawing.Font("Segoe UI", 6.8f, FontStyle.Bold))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                {
                    graphics.FillPath(badgeBrush, badgePath);
                    graphics.DrawString(viewSummary, textFont, Brushes.White, badgeRect, sf);
                }

                // 3. Linha 2: Botão [ Aplicar Viewport ] e Botão [ Salvar Named ]
                DrawActionPill(graphics, m_btnApplyRect, "● Aplicar Viewport", Color.FromArgb(16, 185, 129)); // Esmeralda
                DrawActionPill(graphics, m_btnSaveRect, "◆ Salvar Named", Color.FromArgb(99, 102, 241)); // Indigo
            }
            else
            {
                base.Render(canvas, graphics, channel);
            }
        }

        private void DrawMiniButton(Graphics g, RectangleF rect, string text, Color bg, Color fg)
        {
            using (var path = CreateRoundedRectangle(rect, 3f))
            using (var brush = new SolidBrush(bg))
            using (var pen = new Pen(Color.FromArgb(100, 116, 139), 0.8f))
            using (var font = new System.Drawing.Font("Segoe UI", 6.5f, FontStyle.Bold))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
                using (var fgBrush = new SolidBrush(fg))
                {
                    g.DrawString(text, font, fgBrush, rect, sf);
                }
            }
        }

        private void DrawActionPill(Graphics g, RectangleF rect, string text, Color accent)
        {
            using (var path = CreateRoundedRectangle(rect, 3.5f))
            using (var bgBrush = new SolidBrush(Color.FromArgb(35, 45, 60)))
            using (var borderPen = new Pen(accent, 0.9f))
            using (var font = new System.Drawing.Font("Segoe UI", 6.5f, FontStyle.Regular))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
                using (var textBrush = new SolidBrush(Color.FromArgb(241, 245, 249)))
                {
                    g.DrawString(text, font, textBrush, rect, sf);
                }
            }
        }

        private GraphicsPath CreateRoundedRectangle(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2f;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;

            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public override GH_ObjectResponse RespondToMouseDown(GH_Canvas sender, GH_CanvasMouseEvent e)
        {
            if (e.Button == MouseButtons.Left)
            {
                var comp = Owner as PillViewGenerator_Component;
                if (comp != null)
                {
                    if (m_btnPrevRect.Contains(e.CanvasLocation))
                    {
                        comp.StepView(-1);
                        return GH_ObjectResponse.Handled;
                    }
                    if (m_btnNextRect.Contains(e.CanvasLocation))
                    {
                        comp.StepView(1);
                        return GH_ObjectResponse.Handled;
                    }
                    if (m_btnApplyRect.Contains(e.CanvasLocation))
                    {
                        comp.TriggerApply();
                        return GH_ObjectResponse.Handled;
                    }
                    if (m_btnSaveRect.Contains(e.CanvasLocation))
                    {
                        comp.TriggerSaveNamedViews();
                        return GH_ObjectResponse.Handled;
                    }
                }
            }
            return base.RespondToMouseDown(sender, e);
        }
    }

    /// <summary>
    /// Matemática pura de orientação ortonormal de câmera para o PillViewGenerator,
    /// sem dependência de WinForms/GH_Component ou chamadas nativas (testável em ambiente headless).
    /// </summary>
    internal static class PillViewCameraMath
    {
        private static bool TryNormalize(Vector3d v, out Vector3d unit)
        {
            if (double.IsNaN(v.X) || double.IsNaN(v.Y) || double.IsNaN(v.Z) ||
                double.IsInfinity(v.X) || double.IsInfinity(v.Y) || double.IsInfinity(v.Z))
            {
                unit = Vector3d.Unset;
                return false;
            }
            double len = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            if (len < 1e-12)
            {
                unit = Vector3d.Unset;
                return false;
            }
            unit = new Vector3d(v.X / len, v.Y / len, v.Z / len);
            return true;
        }

        private static double Dot(Vector3d a, Vector3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        private static Vector3d Cross(Vector3d a, Vector3d b) =>
            new Vector3d(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public static void ComputeOrthonormalCameraFrame(
            Vector3d rawCamDir,
            Vector3d fallbackCamDir,
            Vector3d rawUp,
            out Vector3d camX,
            out Vector3d camUp,
            out Vector3d camDir)
        {
            if (!TryNormalize(rawCamDir, out camDir) && !TryNormalize(fallbackCamDir, out camDir))
                camDir = new Vector3d(0, 0, -1);

            double dUp = Dot(rawUp, camDir);
            Vector3d projUp = new Vector3d(rawUp.X - camDir.X * dUp, rawUp.Y - camDir.Y * dUp, rawUp.Z - camDir.Z * dUp);
            if (!TryNormalize(projUp, out camUp))
            {
                Vector3d refAxis = Math.Abs(camDir.Z) < 0.9 ? new Vector3d(0, 0, 1) : new Vector3d(0, 1, 0);
                double dRef = Dot(refAxis, camDir);
                Vector3d projRef = new Vector3d(refAxis.X - camDir.X * dRef, refAxis.Y - camDir.Y * dRef, refAxis.Z - camDir.Z * dRef);
                if (!TryNormalize(projRef, out camUp)) camUp = new Vector3d(0, 1, 0);
            }

            Vector3d camZ = new Vector3d(-camDir.X, -camDir.Y, -camDir.Z);
            if (!TryNormalize(Cross(camUp, camZ), out camX)) camX = new Vector3d(1, 0, 0);
            if (!TryNormalize(Cross(camZ, camX), out camUp)) camUp = new Vector3d(0, 1, 0);
        }

        /// <summary>
        /// Calcula um vetor Up temporário estritamente perpendicular tanto à direção atual (fromDir)
        /// quanto à direção alvo (toDir), eliminando qualquer singularidade/gimbal-lock do ON_Viewport
        /// em transições como Right → Top, Front ↔ Top, Back ↔ Top ou Top ↔ Bottom.
        /// </summary>
        public static Vector3d ComputeSafeIntermediateUp(Vector3d fromDir, Vector3d toDir, Vector3d fallbackOrthoToToDir)
        {
            if (TryNormalize(fromDir, out Vector3d fUnit) && TryNormalize(toDir, out Vector3d tUnit))
            {
                Vector3d cross = Cross(fUnit, tUnit);
                double crossLen = Math.Sqrt(cross.X * cross.X + cross.Y * cross.Y + cross.Z * cross.Z);
                if (crossLen > 0.1)
                    return new Vector3d(cross.X / crossLen, cross.Y / crossLen, cross.Z / crossLen);
            }
            // fromDir e toDir são paralelos ou antiparalelos: qualquer vetor ortogonal a toDir é ortogonal a ambos
            if (TryNormalize(toDir, out Vector3d tNorm))
            {
                double dFb = Dot(fallbackOrthoToToDir, tNorm);
                Vector3d fb = new Vector3d(
                    fallbackOrthoToToDir.X - tNorm.X * dFb,
                    fallbackOrthoToToDir.Y - tNorm.Y * dFb,
                    fallbackOrthoToToDir.Z - tNorm.Z * dFb);
                if (TryNormalize(fb, out Vector3d fbUnit)) return fbUnit;
                Vector3d refAxis = Math.Abs(tNorm.Z) < 0.9 ? new Vector3d(0, 0, 1) : new Vector3d(0, 1, 0);
                if (TryNormalize(Cross(tNorm, refAxis), out Vector3d orthUnit)) return orthUnit;
            }
            return new Vector3d(1, 0, 0);
        }

        /// <summary>
        /// Detecta o ângulo dominante (em radianos, no intervalo (-45°, +45°]) a partir de segmentos 2D horizontais
        /// das arestas de uma geometria (Brep, Mesh, Curve, Box), usando média circular de simetria quádrupla (4θ)
        /// ponderada pelo comprimento horizontal.
        /// </summary>
        public static double DetectDominantAxisAngleFromSegments(IReadOnlyList<(double dx, double dy)> segments)
        {
            if (segments == null || segments.Count == 0) return 0.0;

            const double minCoherence = 0.25;
            const double snapZeroRad = 0.25 * Math.PI / 180.0;

            double sumCos = 0.0, sumSin = 0.0, weightSum = 0.0;
            for (int i = 0; i < segments.Count; i++)
            {
                double dx = segments[i].dx;
                double dy = segments[i].dy;
                if (double.IsNaN(dx) || double.IsNaN(dy) || double.IsInfinity(dx) || double.IsInfinity(dy))
                    continue;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-6) continue;
                double ang = Math.Atan2(dy, dx);
                sumCos += len * Math.Cos(4.0 * ang);
                sumSin += len * Math.Sin(4.0 * ang);
                weightSum += len;
            }

            if (weightSum <= 1e-6) return 0.0;
            double coherence = Math.Sqrt(sumCos * sumCos + sumSin * sumSin) / weightSum;
            if (coherence < minCoherence) return 0.0;

            double theta = 0.25 * Math.Atan2(sumSin, sumCos);
            return Math.Abs(theta) < snapZeroRad ? 0.0 : theta;
        }

        /// <summary>
        /// Converte o ângulo horizontal do eixo principal do objeto (0° = World X) para o vetor Frente (uF)
        /// correspondente (para 0°, uF = +Y e uR = Cross(uF, Z) = +X).
        /// </summary>
        public static Vector3d FrontVectorFromAxisAngle(double angleRad)
        {
            return new Vector3d(-Math.Sin(angleRad), Math.Cos(angleRad), 0.0);
        }

        public static bool TryParseCutPlane(
            object raw,
            BoundingBox modelBbox,
            Vector3d modelFront,
            Vector3d cameraDirectionIntoModel,
            out Plane cutPlane)
        {
            cutPlane = Plane.Unset;
            if (raw == null) return false;
            if (raw is IGH_Goo goo) raw = goo.ScriptVariable();
            if (raw == null) return false;

            Point3d center = modelBbox.IsValid ? modelBbox.Center : Point3d.Origin;
            Vector3d camDir = NormalizeVec(cameraDirectionIntoModel, new Vector3d(0, 0, -1));
            Vector3d front = NormalizeVec(new Vector3d(modelFront.X, modelFront.Y, 0.0), Vector3d.YAxis);
            Vector3d right = new Vector3d(front.Y, -front.X, 0.0);

            if (raw is Plane pl && pl.IsValid)
            {
                cutPlane = OrientPlaneToKeep(pl, camDir);
                return true;
            }
            if (raw is Line ln && ln.IsValid && ln.Length > 1e-6)
            {
                Vector3d d = NormalizeVec(new Vector3d(ln.Direction.X, ln.Direction.Y, 0.0), Vector3d.XAxis);
                cutPlane = OrientPlaneToKeep(MakePlaneManaged(ln.From, d, Vector3d.ZAxis), camDir);
                return true;
            }
            if (raw is Curve crv && crv.IsValid)
            {
                Point3d p0 = crv.PointAtStart;
                Point3d p1 = crv.PointAtEnd;
                Vector3d d = NormalizeVec(new Vector3d(p1.X - p0.X, p1.Y - p0.Y, 0.0), Vector3d.XAxis);
                cutPlane = OrientPlaneToKeep(MakePlaneManaged(p0, d, Vector3d.ZAxis), camDir);
                return true;
            }
            if (raw is double zNum && !double.IsNaN(zNum) && !double.IsInfinity(zNum))
            {
                cutPlane = BuildHorizontalCut(center, zNum, camDir);
                return true;
            }
            if (raw is int zInt)
            {
                cutPlane = BuildHorizontalCut(center, zInt, camDir);
                return true;
            }
            if (raw is string text)
            {
                string s = text.Trim();
                if (string.IsNullOrEmpty(s)) return false;
                string low = s.ToLowerInvariant();
                if (low == "none" || low == "nenhum" || low == "off" || low == "null" || low == "-")
                    return false;

                var inv = System.Globalization.CultureInfo.InvariantCulture;
                string norm = low.Replace(',', '.').Replace(':', '=');

                if (double.TryParse(norm, System.Globalization.NumberStyles.Float, inv, out double directZ))
                {
                    cutPlane = BuildHorizontalCut(center, directZ, camDir);
                    return true;
                }
                if (norm.StartsWith("z=") && double.TryParse(norm.Substring(2), System.Globalization.NumberStyles.Float, inv, out double zv))
                {
                    cutPlane = BuildHorizontalCut(center, zv, camDir);
                    return true;
                }
                if (norm.StartsWith("x=") && double.TryParse(norm.Substring(2), System.Globalization.NumberStyles.Float, inv, out double xv))
                {
                    cutPlane = OrientPlaneToKeep(MakePlaneManaged(new Point3d(xv, center.Y, center.Z), Vector3d.YAxis, Vector3d.ZAxis), camDir);
                    return true;
                }
                if (norm.StartsWith("y=") && double.TryParse(norm.Substring(2), System.Globalization.NumberStyles.Float, inv, out double yv))
                {
                    cutPlane = OrientPlaneToKeep(MakePlaneManaged(new Point3d(center.X, yv, center.Z), Vector3d.XAxis, Vector3d.ZAxis), camDir);
                    return true;
                }
                if (norm == "center" || norm == "centro" || norm.StartsWith("slice=") || norm.StartsWith("corte="))
                {
                    double frac = 0.5;
                    int eq = norm.IndexOf('=');
                    if (eq > 0 && double.TryParse(norm.Substring(eq + 1), System.Globalization.NumberStyles.Float, inv, out double parsedFrac))
                        frac = Math.Max(0.01, Math.Min(0.99, parsedFrac));

                    Point3d pt = center;
                    if (modelBbox.IsValid)
                    {
                        Point3d[] corners = modelBbox.GetCorners();
                        double minProj = double.MaxValue, maxProj = double.MinValue;
                        for (int i = 0; i < corners.Length; i++)
                        {
                            double pr = corners[i].X * camDir.X + corners[i].Y * camDir.Y + corners[i].Z * camDir.Z;
                            if (pr < minProj) minProj = pr;
                            if (pr > maxProj) maxProj = pr;
                        }
                        double targetProj = minProj + frac * (maxProj - minProj);
                        double curProj = center.X * camDir.X + center.Y * camDir.Y + center.Z * camDir.Z;
                        pt = center + camDir * (targetProj - curProj);
                    }
                    Vector3d refUp = Math.Abs(camDir.Z) < 0.98 ? Vector3d.ZAxis : front;
                    Vector3d px = NormalizeVec(CrossVec(refUp, camDir), right);
                    Vector3d py = NormalizeVec(CrossVec(camDir, px), refUp);
                    cutPlane = MakePlaneManaged(pt, px, py);
                    return true;
                }
                if (norm.StartsWith("angle=") || norm.StartsWith("ang="))
                {
                    int eq = norm.IndexOf('=');
                    if (double.TryParse(norm.Substring(eq + 1), System.Globalization.NumberStyles.Float, inv, out double angDeg))
                    {
                        double rad = angDeg * Math.PI / 180.0;
                        Vector3d lineDir = new Vector3d(Math.Cos(rad), Math.Sin(rad), 0.0);
                        cutPlane = OrientPlaneToKeep(MakePlaneManaged(center, lineDir, Vector3d.ZAxis), camDir);
                        return true;
                    }
                }
            }

            return false;
        }

        private static Plane MakePlaneManaged(Point3d origin, Vector3d xAxis, Vector3d yAxis)
        {
            Vector3d ux = NormalizeVec(xAxis, Vector3d.XAxis);
            Vector3d uz = NormalizeVec(CrossVec(ux, yAxis), Vector3d.ZAxis);
            Vector3d uy = NormalizeVec(CrossVec(uz, ux), Vector3d.YAxis);
            return new Plane { Origin = origin, XAxis = ux, YAxis = uy, ZAxis = uz };
        }

        private static Plane BuildHorizontalCut(Point3d center, double zHeight, Vector3d camDir)
        {
            var pt = new Point3d(center.X, center.Y, zHeight);
            return camDir.Z > 0.15
                ? MakePlaneManaged(pt, Vector3d.XAxis, Vector3d.YAxis)
                : MakePlaneManaged(pt, Vector3d.XAxis, -Vector3d.YAxis);
        }

        private static Plane OrientPlaneToKeep(Plane pl, Vector3d keepDir)
        {
            double dot = pl.ZAxis.X * keepDir.X + pl.ZAxis.Y * keepDir.Y + pl.ZAxis.Z * keepDir.Z;
            if (dot < -1e-6)
                pl = new Plane { Origin = pl.Origin, XAxis = pl.XAxis, YAxis = -pl.YAxis, ZAxis = -pl.ZAxis };
            return pl;
        }

        private static Vector3d CrossVec(Vector3d a, Vector3d b) =>
            new Vector3d(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        private static Vector3d NormalizeVec(Vector3d v, Vector3d fallback)
        {
            double len = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            return len > 1e-12 ? new Vector3d(v.X / len, v.Y / len, v.Z / len) : fallback;
        }
    }
}
