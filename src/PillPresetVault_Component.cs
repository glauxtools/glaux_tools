// PillPresetVault_Component.cs
// Cofre de Variantes / Snapshots para o ecossistema de Pilulas do BURAQUEIRA Tools.
// Grava o estado completo de multiplos parametros, materiais e do Hub em slots de memoria.
// Alterna opcoes com 1 clique, dispara atualizacao no canvas e gerencia variantes por duplo clique.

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
using Grasshopper.Kernel.Special;
using Grasshopper.Kernel.Types;

namespace Buraqueira_Tools
{
    [Serializable]
    public class PillVaultVariable
    {
        public Guid ParamGuid { get; set; }
        public string ObjectName { get; set; }
        public string ObjectType { get; set; } // "Slider", "Toggle", "Panel", "ValueList", "Bundle", "Param"
        public double? NumberValue { get; set; }
        public bool? BoolValue { get; set; }
        public string TextValue { get; set; }
        public string BundleJson { get; set; } // Se for um PillBundle completo
        public string SerializedXml { get; set; } // Estado completo serializado de componentes/pilhas
        public List<string> SerializedValues { get; set; } = new List<string>();
    }

    [Serializable]
    public class PillVaultVariant
    {
        public string Name { get; set; } = "Variante";
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public List<PillVaultVariable> Variables { get; set; } = new List<PillVaultVariable>();

        public string GetSummary()
        {
            var parts = new List<string>();
            foreach (var v in Variables)
            {
                if (!string.IsNullOrEmpty(v.BundleJson)) parts.Add($"{v.ObjectName} [Bundle]");
                else if (v.ObjectType == "Component") parts.Add(PillVaultComponentSummary.FormatComponentTag(v.ObjectName, v.SerializedXml));
                else if (v.ObjectType == "ControlState") parts.Add($"{v.ObjectName} [Painel]");
                else if (v.NumberValue.HasValue) parts.Add($"{v.ObjectName}={v.NumberValue.Value:F2}");
                else if (v.BoolValue.HasValue) parts.Add($"{v.ObjectName}={v.BoolValue.Value}");
                else if (!string.IsNullOrEmpty(v.TextValue)) parts.Add($"{v.ObjectName}={v.TextValue}");
                else parts.Add(v.ObjectName);
            }
            return string.Join("; ", parts);
        }
    }

    public class PillPresetVault_Component : GH_Component
    {
        public List<PillVaultVariant> Presets { get; set; } = new List<PillVaultVariant>();
        public int ActivePresetIndex { get; set; } = -1;
        public List<Guid> TargetGuids { get; set; } = new List<Guid>();
        public bool SuppressDefaultWires { get; set; } = true;
        private bool _prevTriggerSave = false;
        private string _lastExternalSelKey = null;
        private string _lastApplyDiagnostic = "";

        public PillPresetVault_Component()
            : base(
                "Pill Preset Vault",
                "PillVault",
                "Cofre de Variantes (Preset Vault) para o ecossistema de Pilulas e Parametros do BURAQUEIRA Tools.\n" +
                "- Grava o estado atual de multiplas variaveis, materiais e do Hub em slots de memoria.\n" +
                "- Botoes: [ + Gravar Variante ] (com campo de nome) e seletor [<] [Opcao] [>] para carregar e sobrescrever o barramento.\n" +
                "- So grava quando clica para adicionar um estado novo (sem gravacao automatica indevida).\n" +
                "- Duplo clique: abre o gerenciador de log com os salvamentos; permite excluir linhas selecionadas e impede escrita manual.\n" +
                "- Cabos estilo Galapagos conectando o cofre a todos os controles monitorados com moldura [VAULT].\n" +
                "- Salva e persiste todas as variantes no proprio arquivo .gh.",
                "Glaux Tools",
                "Pills")
        {
        }

        public override Guid ComponentGuid => new Guid("C9B2D3E4-F5A6-7B8C-9D0E-1F2A3B4C5D6E");

        protected override Bitmap Icon => GlauxToolsIcons.PillPresetVault;

        public override void CreateAttributes()
        {
            m_attributes = new PillPresetVaultAttributes(this);
        }

        public override void AddedToDocument(GH_Document document)
        {
            base.AddedToDocument(document);
            HideDefaultWires();
        }

        public void HideDefaultWires()
        {
            if (Params?.Input != null && Params.Input.Count > 0 && Params.Input[0] != null)
            {
                Params.Input[0].WireDisplay = GH_ParamWireDisplay.hidden;
            }
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            // 0: Parametros, Materiais ou Hub a Monitorar
            pManager.AddGenericParameter(
                "Hub / Parameters", "Hub",
                "Conecte aqui o PillBundle, ou multiplos Sliders, Toggles, Paineis ou Parametros que deseja gravar nas variantes.",
                GH_ParamAccess.list);
            pManager[0].Optional = true;

            // 1: Nome da Variante (Opcional, para salvar via fio)
            pManager.AddTextParameter(
                "Variant Name", "Name",
                "Nome para a nova variante a ser gravada (opcional, pode usar o botao [ + Gravar ] no componente).",
                GH_ParamAccess.item,
                "Opcao_A");
            pManager[1].Optional = true;

            // 2: Disparador de Gravacao (Opcional, para salvar via botao)
            pManager.AddBooleanParameter(
                "Trigger Save", "Save",
                "Pulso (True) para gravar o estado atual como uma nova variante.",
                GH_ParamAccess.item,
                false);
            pManager[2].Optional = true;

            // 3: Selecionar Variante (Opcional, indice ou nome)
            pManager.AddGenericParameter(
                "Select Variant", "Sel",
                "Indice (0, 1, 2...) ou Nome da variante para restaurar via fio.",
                GH_ParamAccess.item);
            pManager[3].Optional = true;
            HideDefaultWires();
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddGenericParameter("Active Bundle", "Bundle", "PillBundle do cenario ativo pronto para conectar em receptores.", GH_ParamAccess.item);
            pManager.AddTextParameter("Active Variant", "Active", "Nome da variante atualmente ativa no cofre.", GH_ParamAccess.item);
            pManager.AddTextParameter("All Variants", "All", "Lista com o nome de todas as variantes gravadas.", GH_ParamAccess.list);
            pManager.AddTextParameter("Summary", "Summ", "Resumo dos valores gravados na variante ativa.", GH_ParamAccess.item);
            pManager.AddIntegerParameter("Total Saved", "Count", "Quantidade total de variantes salvas no cofre.", GH_ParamAccess.item);
        }

        public override void AppendAdditionalMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalMenuItems(menu);
            Menu_AppendSeparator(menu);

                        string curName = (ActivePresetIndex >= 0 && ActivePresetIndex < Presets.Count) ? Presets[ActivePresetIndex].Name : null;
            if (!string.IsNullOrEmpty(curName))
            {
                Menu_AppendItem(menu, $"Sobrescrever / Atualizar '{curName}' com Estado Atual", (s, e) =>
                {
                    RecordUndoEvent("Atualizar Variante");
                    CaptureCurrentState(curName);
                    ExpireSolution(true);
                });
            }
            Menu_AppendItem(menu, "Gravar Nova Variante...", (s, e) =>
            {
                if (m_attributes is PillPresetVaultAttributes vaultAttr)
                {
                    vaultAttr.PromptAndSaveNewVariant();
                }
            });
            Menu_AppendSeparator(menu);

            Menu_AppendItem(menu, "Conectar Pilhas/Componentes Selecionados", (s, e) =>
            {
                var doc = OnPingDocument();
                if (doc == null) return;
                int added = 0;
                foreach (var obj in doc.SelectedObjects())
                {
                    if (obj == this) continue;
                    if (!TargetGuids.Contains(obj.InstanceGuid))
                    {
                        TargetGuids.Add(obj.InstanceGuid);
                        added++;
                    }
                }
                if (added > 0)
                {
                    RecordUndoEvent("Conectar Pilhas");
                    ExpireSolution(true);
                }
            });

            if (TargetGuids.Count > 0)
            {
                Menu_AppendItem(menu, "âŒ Desconectar Todas as Pilhas", (s, e) =>
                {
                    RecordUndoEvent("Desconectar Pilhas");
                    TargetGuids.Clear();
                    ExpireSolution(true);
                });

                var subMenu = Menu_AppendItem(menu, $"ðŸ“¦ Pilhas Conectadas ({TargetGuids.Count})");
                var doc = OnPingDocument();
                if (doc != null)
                {
                    foreach (var id in TargetGuids.ToArray())
                    {
                        var obj = doc.FindObject(id, true);
                        string name = obj != null ? (string.IsNullOrWhiteSpace(obj.NickName) ? obj.Name : obj.NickName) : "Objeto";
                        Menu_AppendItem(subMenu.DropDown, $"Desconectar: {name}", (s, e) =>
                        {
                            TargetGuids.Remove(id);
                            ExpireSolution(true);
                        });
                    }
                }
            }
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string newName = "Opcao_Nova";
            DA.GetData(1, ref newName);

            bool triggerSave = false;
            DA.GetData(2, ref triggerSave);

            if (triggerSave && !_prevTriggerSave)
            {
                CaptureCurrentState(newName, expireAfter: false);
            }
            _prevTriggerSave = triggerSave;

            // Selecao externa via entrada 3 (suporta GH_Integer, GH_Number, GH_String, nome ou índice)
            object rawSel = null;
            if (DA.GetData(3, ref rawSel) && rawSel != null)
            {
                var names = new List<string>(Presets.Count);
                for (int i = 0; i < Presets.Count; i++) names.Add(Presets[i].Name);

                int targetIdx = PillVaultSelectionResolver.ResolveIndex(rawSel, names, out string selKey);
                bool selChanged = !string.Equals(selKey, _lastExternalSelKey, StringComparison.Ordinal);
                _lastExternalSelKey = selKey;

                if (selChanged && targetIdx >= 0 && targetIdx < Presets.Count && targetIdx != ActivePresetIndex)
                {
                    ApplyVariant(targetIdx);
                }
            }
            else
            {
                _lastExternalSelKey = null;
            }

            if (!string.IsNullOrEmpty(_lastApplyDiagnostic))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, _lastApplyDiagnostic);
            }

            // Obter bundle ativo se existir
            PillBundle activeBundle = null;
            if (ActivePresetIndex >= 0 && ActivePresetIndex < Presets.Count)
            {
                var cur = Presets[ActivePresetIndex];
                foreach (var v in cur.Variables)
                {
                    if (!string.IsNullOrEmpty(v.BundleJson))
                    {
                        activeBundle = PillBundle.FromJson(v.BundleJson);
                        break;
                    }
                }
            }

            string activeName = (ActivePresetIndex >= 0 && ActivePresetIndex < Presets.Count)
                ? Presets[ActivePresetIndex].Name
                : "(Nenhuma Ativa)";

            var allNames = new List<string>();
            foreach (var p in Presets) allNames.Add(p.Name);

            string summary = (ActivePresetIndex >= 0 && ActivePresetIndex < Presets.Count)
                ? Presets[ActivePresetIndex].GetSummary()
                : "Cofre Vazio ou Nenhuma Selecionada";

            if (activeBundle != null) DA.SetData(0, new GH_ObjectWrapper(activeBundle));
            DA.SetData(1, activeName);
            DA.SetDataList(2, allNames);
            DA.SetData(3, summary);
            DA.SetData(4, Presets.Count);

            this.Message = $"[VAULT] {Presets.Count} var";
        }

        public List<IGH_DocumentObject> GetMonitoredObjects()
        {
            var list = new List<IGH_DocumentObject>();
            var doc = OnPingDocument();

            // 1. Objetos conectados diretamente via conexao estilo Galapagos (TargetGuids)
            if (doc != null)
            {
                for (int i = TargetGuids.Count - 1; i >= 0; i--)
                {
                    var id = TargetGuids[i];
                    var obj = doc.FindObject(id, true);
                    if (obj == null)
                    {
                        TargetGuids.RemoveAt(i);
                        continue;
                    }
                    if (obj is GH_Group grp)
                    {
                        foreach (var member in grp.Objects())
                        {
                            if (member == null || member == this || member is GH_Group || member is GH_Scribble || member is GH_Markup) continue;
                            if (!list.Contains(member))
                            {
                                list.Add(member);
                                CollectUpstream(member, list);
                            }
                        }
                        continue;
                    }
                    if (!list.Contains(obj) && obj != this)
                    {
                        list.Add(obj);
                        CollectUpstream(obj, list);
                    }
                }
            }

            // 2. Objetos conectados via fio tradicional no input 0
            if (Params.Input.Count > 0)
            {
                foreach (var src in Params.Input[0].Sources)
                {
                    if (src == null) continue;
                    var docObj = src.Attributes?.GetTopLevel?.DocObject;
                    if (docObj != null && !list.Contains(docObj) && docObj != this)
                    {
                        list.Add(docObj);
                        CollectUpstream(docObj, list);
                    }
                }
            }
            return list;
        }

        private void CollectUpstream(IGH_DocumentObject obj, List<IGH_DocumentObject> visited)
        {
            if (obj == null) return;

            var inputs = new List<IGH_Param>();
            if (obj is IGH_Component comp && comp.Params?.Input != null)
            {
                inputs.AddRange(comp.Params.Input);
            }
            else if (obj is IGH_Param param)
            {
                inputs.Add(param);
            }

            foreach (var inp in inputs)
            {
                if (inp?.Sources == null) continue;
                foreach (var src in inp.Sources)
                {
                    if (src == null) continue;
                    var upstreamObj = src.Attributes?.GetTopLevel?.DocObject;
                    if (upstreamObj != null && !visited.Contains(upstreamObj) && upstreamObj != this)
                    {
                        visited.Add(upstreamObj);
                        CollectUpstream(upstreamObj, visited);
                    }
                }
            }
        }

                public void OverwriteVariant(int index)
        {
            if (index < 0 || index >= Presets.Count) return;
            string targetName = Presets[index].Name;
            CaptureCurrentState(targetName);
        }

        public void CaptureCurrentState(string variantName, bool expireAfter = true)
        {
            if (string.IsNullOrWhiteSpace(variantName))
            {
                variantName = $"Variante_{Presets.Count + 1}";
            }

            _lastApplyDiagnostic = "";
            var variant = new PillVaultVariant
            {
                Name = variantName.Trim(),
                Timestamp = DateTime.Now
            };

            var monitored = GetMonitoredObjects();
            if (monitored.Count == 0)
            {
                _lastApplyDiagnostic = "Nenhum componente conectado ao Pill Preset Vault. Arraste o conector roxo 'Hub' até o Estúdio ou controles antes de salvar.";
            }

            foreach (var obj in monitored)
            {
                var pv = new PillVaultVariable
                {
                    ParamGuid = obj.InstanceGuid,
                    ObjectName = string.IsNullOrWhiteSpace(obj.NickName) ? obj.Name : obj.NickName
                };

                if (obj is GH_NumberSlider slider)
                {
                    pv.ObjectType = "Slider";
                    pv.NumberValue = (double)slider.CurrentValue;
                    pv.TextValue = slider.CurrentValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                else if (obj is GH_BooleanToggle toggle)
                {
                    pv.ObjectType = "Toggle";
                    pv.BoolValue = toggle.Value;
                    pv.TextValue = toggle.Value.ToString();
                }
                else if (obj is GH_Panel panel)
                {
                    pv.ObjectType = "Panel";
                    pv.TextValue = panel.UserText;
                }
                else if (obj is GH_ValueList vlist)
                {
                    pv.ObjectType = "ValueList";
                    if (vlist.SelectedItems.Count > 0)
                    {
                        pv.TextValue = vlist.SelectedItems[0].Name;
                        if (double.TryParse(vlist.SelectedItems[0].Expression, out double val)) pv.NumberValue = val;
                    }
                }
                else if (obj is IPillControlStateProvider provider)
                {
                    // Pill Dashboard: só o estado dos controles (a configuração e a posição do painel não mudam ao aplicar)
                    pv.ObjectType = "ControlState";
                    pv.TextValue = string.Join("\n", provider.ExportStateLines());
                }
                else if (obj is IGH_Component comp)
                {
                    pv.ObjectType = "Component";
                    try
                    {
                        var chunk = new GH_LooseChunk("ComponentState");
                        comp.Write(chunk);
                        pv.SerializedXml = chunk.Serialize_Xml();
                    }
                    catch (Exception ex)
                    {
                        _lastApplyDiagnostic = $"Erro ao salvar estado de '{pv.ObjectName}': {ex.Message}";
                    }
                }
                else if (obj is IGH_Param param)
                {
                    pv.ObjectType = "Param";
                    foreach (var data in param.VolatileData.AllData(true))
                    {
                        if (data is GH_ObjectWrapper wrapper && wrapper.Value is PillBundle bundle)
                        {
                            pv.ObjectType = "Bundle";
                            pv.BundleJson = bundle.ToJson();
                            break;
                        }
                        if (data != null) pv.SerializedValues.Add(data.ToString());
                    }
                    if (pv.ObjectType == "Param" && param.SourceCount == 0)
                    {
                        try
                        {
                            var chunk = new GH_LooseChunk("ParamState");
                            param.Write(chunk);
                            pv.SerializedXml = chunk.Serialize_Xml();
                        }
                        catch { }
                    }
                }

                variant.Variables.Add(pv);
            }

            RecordUndoEvent("Gravar Variante");
            // Substituir se ja existir com o mesmo nome, ou adicionar nova
            int existingIdx = Presets.FindIndex(p => p.Name.Equals(variant.Name, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
            {
                Presets[existingIdx] = variant;
                ActivePresetIndex = existingIdx;
            }
            else
            {
                Presets.Add(variant);
                ActivePresetIndex = Presets.Count - 1;
            }

            var doc = OnPingDocument();
            if (doc != null)
            {
                doc.Modified();
            }

            if (expireAfter)
            {
                ExpireSolution(true);
            }
        }

        public void ApplyVariant(int index, bool triggerNewSolution = true)
        {
            if (index < 0 || index >= Presets.Count) return;

            ActivePresetIndex = index;
            var doc = OnPingDocument();
            if (doc == null) return;

            Action doApplyBody = () =>
            {
                _lastApplyDiagnostic = "";
                var variant = Presets[index];
                var monitoredFallback = GetMonitoredObjects();
                int appliedCount = 0;

                if (variant.Variables.Count == 0)
                {
                    _lastApplyDiagnostic = $"Variante '{variant.Name}' não tem nenhum objeto gravado. Conecte o Estúdio ou controles ao Vault e clique em SALVAR.";
                }

                foreach (var v in variant.Variables)
                {
                    var obj = doc.FindObject(v.ParamGuid, false);

                    // Fallback seguro se o componente foi recriado/colado mas continua monitorado com o mesmo nome e tipo
                    if (obj == null && monitoredFallback.Count > 0)
                    {
                        var candidates = monitoredFallback.FindAll(m =>
                        {
                            string mName = string.IsNullOrWhiteSpace(m.NickName) ? m.Name : m.NickName;
                            if (!string.Equals(mName, v.ObjectName, StringComparison.OrdinalIgnoreCase)) return false;
                            if (v.ObjectType == "Component") return m is IGH_Component;
                            if (v.ObjectType == "Slider") return m is GH_NumberSlider;
                            if (v.ObjectType == "Toggle") return m is GH_BooleanToggle;
                            if (v.ObjectType == "Panel") return m is GH_Panel;
                            if (v.ObjectType == "ValueList") return m is GH_ValueList;
                            if (v.ObjectType == "ControlState") return m is IPillControlStateProvider;
                            return true;
                        });
                        if (candidates.Count == 1)
                        {
                            obj = candidates[0];
                            v.ParamGuid = obj.InstanceGuid;
                        }
                    }

                    if (obj == null) continue;

                    if (obj is GH_NumberSlider slider && v.NumberValue.HasValue)
                    {
                        slider.SetSliderValue((decimal)v.NumberValue.Value);
                        slider.ExpireSolution(false);
                        appliedCount++;
                    }
                    else if (obj is GH_BooleanToggle toggle && v.BoolValue.HasValue)
                    {
                        toggle.Value = v.BoolValue.Value;
                        toggle.ExpireSolution(false);
                        appliedCount++;
                    }
                    else if (obj is GH_Panel panel && v.TextValue != null)
                    {
                        panel.SetUserText(v.TextValue);
                        panel.ExpireSolution(false);
                        appliedCount++;
                    }
                    else if (obj is GH_ValueList vlist && !string.IsNullOrEmpty(v.TextValue))
                    {
                        for (int itemIdx = 0; itemIdx < vlist.ListItems.Count; itemIdx++)
                        {
                            if (vlist.ListItems[itemIdx].Name.Equals(v.TextValue, StringComparison.OrdinalIgnoreCase))
                            {
                                vlist.SelectItem(itemIdx);
                                vlist.ExpireSolution(false);
                                appliedCount++;
                                break;
                            }
                        }
                    }
                    else if (obj is IPillControlStateProvider provider && v.ObjectType == "ControlState" && v.TextValue != null)
                    {
                        provider.ImportStateLines(v.TextValue.Split('\n'));
                        if (obj is IGH_ActiveObject activeObj) activeObj.ExpireSolution(false);
                        appliedCount++;
                    }
                    else if (obj is IGH_Component comp && !string.IsNullOrEmpty(v.SerializedXml))
                    {
                        string err;
                        if (ApplyComponentStateSafely(comp, v.SerializedXml, out err))
                        {
                            appliedCount++;
                        }
                        else if (!string.IsNullOrEmpty(err))
                        {
                            _lastApplyDiagnostic = $"Erro ao restaurar '{v.ObjectName}': {err}";
                        }
                    }
                    else if (obj is IGH_Param param && param.SourceCount == 0 && !string.IsNullOrEmpty(v.SerializedXml))
                    {
                        if (ApplyParamStateSafely(param, v.SerializedXml))
                        {
                            appliedCount++;
                        }
                    }
                }

                if (variant.Variables.Count > 0 && appliedCount == 0 && string.IsNullOrEmpty(_lastApplyDiagnostic))
                {
                    _lastApplyDiagnostic = $"Nenhum componente da variante '{variant.Name}' foi encontrado ou tinha estado gravado.";
                }

                // Sempre expira o próprio Vault para atualizar Active, Summary e Bundle na saída
                this.ExpireSolution(false);
                Grasshopper.Instances.RedrawCanvas();
            };

            if (!triggerNewSolution)
            {
                doApplyBody();
                return;
            }

            // Usa ScheduleSolution oficial do Grasshopper: evita colisão com mouse/solução ativa,
            // garante recálculo completo dos objetos expirados e redesenha a viewport 3D do Rhino.
            doc.ScheduleSolution(1, d =>
            {
                doApplyBody();
            });

            try
            {
                Rhino.RhinoApp.InvokeOnUiThread((Action)(() =>
                {
                    try { Rhino.RhinoDoc.ActiveDoc?.Views?.Redraw(); } catch { }
                }));
            }
            catch { }
        }

        /// <summary>
        /// Restaura o estado serializado de um IGH_Component (ex.: Estúdio de Teatro 3D) SEM desconectar
        /// seus fios de entrada/saída, sem recriar seus parâmetros e sem deslocar sua posição no canvas.
        /// Funciona inclusive para variantes já gravadas em arquivos .gh antigos.
        /// </summary>
        private static bool ApplyComponentStateSafely(IGH_Component comp, string serializedXml, out string error)
        {
            error = null;
            if (comp == null || string.IsNullOrEmpty(serializedXml)) return false;

            // 1. Snapshot de segurança de todas as conexões vivas (entradas + saídas) e posição no canvas
            PointF? savedPivot = comp.Attributes != null ? (PointF?)comp.Attributes.Pivot : null;
            int inCount = comp.Params?.Input?.Count ?? 0;
            int outCount = comp.Params?.Output?.Count ?? 0;

            var savedInputSources = new List<IGH_Param>[inCount];
            for (int i = 0; i < inCount; i++)
            {
                var inp = comp.Params.Input[i];
                savedInputSources[i] = inp != null ? new List<IGH_Param>(inp.Sources) : new List<IGH_Param>();
            }

            var savedOutputRecipients = new List<IGH_Param>[outCount];
            for (int j = 0; j < outCount; j++)
            {
                var outp = comp.Params.Output[j];
                savedOutputRecipients[j] = outp != null ? new List<IGH_Param>(outp.Recipients) : new List<IGH_Param>();
            }

            bool ok = false;
            try
            {
                var chunk = new GH_LooseChunk("ComponentState");
                chunk.Deserialize_Xml(serializedXml);

                // 2. Preserva PersistentData apenas de entradas DESCONECTADAS (nunca toca em fios ou saídas!)
                var unconnectedPersistent = new Dictionary<int, GH_LooseChunk>();
                if (comp.Params?.Input != null)
                {
                    var paramChunk = chunk.FindChunk("ParameterData");
                    if (paramChunk != null)
                    {
                        for (int i = 0; i < comp.Params.Input.Count; i++)
                        {
                            var inp = comp.Params.Input[i];
                            if (inp == null || inp.SourceCount > 0) continue;
                            var inSub = paramChunk.FindChunk("InputParam", i);
                            var persSub = inSub?.FindChunk("PersistentData") as GH_Chunk;
                            if (persSub != null)
                            {
                                var copy = new GH_LooseChunk("PersistentData");
                                copy.CopyValuesFromChunk(persSub);
                                unconnectedPersistent[i] = copy;
                            }
                        }
                    }
                }

                // 3. Remove ParameterData, Attributes e metadados estruturais para que comp.Read(chunk)
                //    restaure APENAS o estado interno do componente (ex.: GlauxStudioStateJson) sem tocar em Params!
                PillVaultChunkSanitizer.SanitizeForLiveRestore(chunk);

                comp.Read(chunk);
                ok = true;

                // 4. Aplica PersistentData somente em entradas desconectadas que suportam leitura de dados persistentes
                foreach (var kv in unconnectedPersistent)
                {
                    int idx = kv.Key;
                    if (idx < 0 || idx >= comp.Params.Input.Count) continue;
                    var inp = comp.Params.Input[idx];
                    if (inp == null || inp.SourceCount > 0) continue;
                    try
                    {
                        var mi = inp.GetType().GetProperty("PersistentData");
                        var persObj = mi?.GetValue(inp);
                        if (persObj is GH_IO.GH_ISerializable ser)
                        {
                            ser.Read(kv.Value);
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                // 5. Rede de segurança: garante que NENHUMA conexão de entrada/saída nem a posição no canvas foram perdidas
                if (savedPivot.HasValue && comp.Attributes != null && comp.Attributes.Pivot != savedPivot.Value)
                {
                    comp.Attributes.Pivot = savedPivot.Value;
                    comp.Attributes.ExpireLayout();
                }

                if (comp.Params?.Input != null)
                {
                    for (int i = 0; i < Math.Min(inCount, comp.Params.Input.Count); i++)
                    {
                        var inp = comp.Params.Input[i];
                        if (inp == null) continue;
                        foreach (var src in savedInputSources[i])
                        {
                            if (src != null && !inp.Sources.Contains(src))
                                inp.AddSource(src);
                        }
                    }
                }

                if (comp.Params?.Output != null)
                {
                    for (int j = 0; j < Math.Min(outCount, comp.Params.Output.Count); j++)
                    {
                        var outp = comp.Params.Output[j];
                        if (outp == null) continue;
                        foreach (var rec in savedOutputRecipients[j])
                        {
                            if (rec != null && !rec.Sources.Contains(outp))
                                rec.AddSource(outp);
                        }
                    }
                }

                comp.ExpireSolution(false);
            }
            return ok;
        }

        private static bool ApplyParamStateSafely(IGH_Param param, string serializedXml)
        {
            if (param == null || string.IsNullOrEmpty(serializedXml)) return false;
            PointF? savedPivot = param.Attributes != null ? (PointF?)param.Attributes.Pivot : null;
            var savedRecipients = new List<IGH_Param>(param.Recipients);
            bool ok = false;
            try
            {
                var chunk = new GH_LooseChunk("ParamState");
                chunk.Deserialize_Xml(serializedXml);
                PillVaultChunkSanitizer.SanitizeForLiveRestore(chunk);
                param.Read(chunk);
                ok = true;
            }
            catch { }
            finally
            {
                if (savedPivot.HasValue && param.Attributes != null && param.Attributes.Pivot != savedPivot.Value)
                {
                    param.Attributes.Pivot = savedPivot.Value;
                    param.Attributes.ExpireLayout();
                }
                foreach (var rec in savedRecipients)
                {
                    if (rec != null && !rec.Sources.Contains(param))
                        rec.AddSource(param);
                }
                param.ExpireSolution(false);
            }
            return ok;
        }

        public void DeleteVariant(int index)
        {
            if (index >= 0 && index < Presets.Count)
            {
                RecordUndoEvent("Excluir Variante");
                Presets.RemoveAt(index);
                if (ActivePresetIndex >= Presets.Count)
                {
                    ActivePresetIndex = Presets.Count - 1;
                }
                var doc = OnPingDocument();
                if (doc != null)
                {
                    doc.Modified();
                }
                ExpireSolution(true);
            }
        }

        // ==========================================
        // PERSISTENCIA NO ARQUIVO .GH
        // ==========================================
        public string ExportPresetsJson()
        {
            try
            {
                var list = new List<Dictionary<string, object>>();
                foreach (var p in Presets)
                {
                    var pDict = new Dictionary<string, object>
                    {
                        { "Name", p.Name ?? "Variante" },
                        { "Timestamp", p.Timestamp.ToString("o", System.Globalization.CultureInfo.InvariantCulture) }
                    };
                    var varsList = new List<Dictionary<string, object>>();
                    foreach (var v in p.Variables)
                    {
                        var vDict = new Dictionary<string, object>
                        {
                            { "Guid", v.ParamGuid.ToString() },
                            { "ObjName", v.ObjectName ?? "" },
                            { "ObjType", v.ObjectType ?? "" }
                        };
                        if (v.NumberValue.HasValue) vDict["NumVal"] = v.NumberValue.Value;
                        if (v.BoolValue.HasValue) vDict["BoolVal"] = v.BoolValue.Value;
                        if (v.TextValue != null) vDict["TxtVal"] = v.TextValue;
                        if (!string.IsNullOrEmpty(v.BundleJson)) vDict["BundleJson"] = v.BundleJson;
                        if (!string.IsNullOrEmpty(v.SerializedXml)) vDict["SerializedXml"] = v.SerializedXml;
                        if (v.SerializedValues != null && v.SerializedValues.Count > 0) vDict["Values"] = v.SerializedValues;
                        varsList.Add(vDict);
                    }
                    pDict["Vars"] = varsList;
                    list.Add(pDict);
                }
                return PillJson.Serialize(list);
            }
            catch
            {
                return "";
            }
        }

        public void ImportPresetsJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return;
            try
            {
                var parsed = PillJson.Deserialize(json);
                if (parsed is List<object> list)
                {
                    Presets.Clear();
                    foreach (var item in list)
                    {
                        if (item is Dictionary<string, object> pDict)
                        {
                            var variant = new PillVaultVariant
                            {
                                Name = pDict.ContainsKey("Name") ? pDict["Name"]?.ToString() : "Variante",
                                Timestamp = pDict.ContainsKey("Timestamp") && DateTime.TryParse(pDict["Timestamp"]?.ToString(), out var dt) ? dt : DateTime.Now
                            };
                            if (pDict.ContainsKey("Vars") && pDict["Vars"] is List<object> varsList)
                            {
                                foreach (var vObj in varsList)
                                {
                                    if (vObj is Dictionary<string, object> vDict)
                                    {
                                        var pv = new PillVaultVariable
                                        {
                                            ParamGuid = vDict.ContainsKey("Guid") && Guid.TryParse(vDict["Guid"]?.ToString(), out var g) ? g : Guid.Empty,
                                            ObjectName = vDict.ContainsKey("ObjName") ? vDict["ObjName"]?.ToString() : "",
                                            ObjectType = vDict.ContainsKey("ObjType") ? vDict["ObjType"]?.ToString() : ""
                                        };
                                        if (vDict.ContainsKey("NumVal") && vDict["NumVal"] != null)
                                            pv.NumberValue = Convert.ToDouble(vDict["NumVal"], System.Globalization.CultureInfo.InvariantCulture);
                                        if (vDict.ContainsKey("BoolVal") && vDict["BoolVal"] != null)
                                            pv.BoolValue = Convert.ToBoolean(vDict["BoolVal"]);
                                        if (vDict.ContainsKey("TxtVal"))
                                            pv.TextValue = vDict["TxtVal"]?.ToString();
                                        if (vDict.ContainsKey("BundleJson"))
                                            pv.BundleJson = vDict["BundleJson"]?.ToString();
                                        if (vDict.ContainsKey("SerializedXml"))
                                            pv.SerializedXml = vDict["SerializedXml"]?.ToString();

                                        variant.Variables.Add(pv);
                                    }
                                }
                            }
                            Presets.Add(variant);
                        }
                    }
                }
            }
            catch { }
        }

        // ==========================================
        // PERSISTENCIA NO ARQUIVO .GH
        // ==========================================
        public override bool Write(GH_IWriter writer)
        {
            try
            {
                writer.SetInt32("TargetGuidCount", TargetGuids.Count);
                for (int g = 0; g < TargetGuids.Count; g++)
                {
                    writer.SetGuid("TargetGuid", g, TargetGuids[g]);
                }

                writer.SetInt32("VaultActiveIndex", ActivePresetIndex);
                writer.SetInt32("PresetCount", Presets.Count);

                // 1. JSON Payload seguro completo (Preservação à prova de falhas)
                string json = ExportPresetsJson();
                if (!string.IsNullOrEmpty(json))
                {
                    writer.SetString("VaultJson", json);
                }

                // 2. Chunks nativos do Grasshopper
                for (int i = 0; i < Presets.Count; i++)
                {
                    try
                    {
                        var pChunk = writer.CreateChunk("Preset", i);
                        var p = Presets[i];
                        pChunk.SetString("Name", p.Name ?? $"Variante_{i + 1}");
                        pChunk.SetDate("Date", p.Timestamp);
                        pChunk.SetInt32("VarCount", p.Variables.Count);
                        for (int j = 0; j < p.Variables.Count; j++)
                        {
                            try
                            {
                                var vChunk = pChunk.CreateChunk("Var", j);
                                var v = p.Variables[j];
                                vChunk.SetGuid("Guid", v.ParamGuid);
                                vChunk.SetString("ObjName", v.ObjectName ?? "");
                                vChunk.SetString("ObjType", v.ObjectType ?? "");
                                if (v.NumberValue.HasValue) vChunk.SetDouble("NumVal", v.NumberValue.Value);
                                if (v.BoolValue.HasValue) vChunk.SetBoolean("BoolVal", v.BoolValue.Value);
                                if (v.TextValue != null) vChunk.SetString("TxtVal", v.TextValue);
                                if (!string.IsNullOrEmpty(v.BundleJson)) vChunk.SetString("BundleJson", v.BundleJson);
                                if (!string.IsNullOrEmpty(v.SerializedXml)) vChunk.SetString("SerializedXml", v.SerializedXml);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            writer.SetBoolean("SuppressDefaultWires", SuppressDefaultWires);
            return base.Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            try
            {
                if (reader.ItemExists("SuppressDefaultWires"))
                {
                    SuppressDefaultWires = reader.GetBoolean("SuppressDefaultWires");
                }

                TargetGuids.Clear();
                if (reader.ItemExists("TargetGuidCount"))
                {
                    int gCount = reader.GetInt32("TargetGuidCount");
                    for (int g = 0; g < gCount; g++)
                    {
                        if (reader.ItemExists("TargetGuid", g))
                        {
                            TargetGuids.Add(reader.GetGuid("TargetGuid", g));
                        }
                    }
                }

                if (reader.ItemExists("VaultActiveIndex"))
                {
                    ActivePresetIndex = reader.GetInt32("VaultActiveIndex");
                }

                // Prioridade 1: Restaurar a partir do JSON seguro completo
                if (reader.ItemExists("VaultJson"))
                {
                    string json = reader.GetString("VaultJson");
                    ImportPresetsJson(json);
                }

                // Prioridade 2: Se não houver JSON ou a lista estiver vazia, ler dos Chunks
                if (Presets.Count == 0 && reader.ItemExists("PresetCount"))
                {
                    int count = reader.GetInt32("PresetCount");
                    for (int i = 0; i < count; i++)
                    {
                        try
                        {
                            var pChunk = reader.FindChunk("Preset", i);
                            if (pChunk == null) continue;
                            var p = new PillVaultVariant
                            {
                                Name = pChunk.ItemExists("Name") ? pChunk.GetString("Name") : $"Variante_{i + 1}",
                                Timestamp = pChunk.ItemExists("Date") ? pChunk.GetDate("Date") : DateTime.Now
                            };
                            if (pChunk.ItemExists("VarCount"))
                            {
                                int varCount = pChunk.GetInt32("VarCount");
                                for (int j = 0; j < varCount; j++)
                                {
                                    try
                                    {
                                        var vChunk = pChunk.FindChunk("Var", j);
                                        if (vChunk == null) continue;
                                        var v = new PillVaultVariable
                                        {
                                            ParamGuid = vChunk.ItemExists("Guid") ? vChunk.GetGuid("Guid") : Guid.Empty,
                                            ObjectName = vChunk.ItemExists("ObjName") ? vChunk.GetString("ObjName") : "",
                                            ObjectType = vChunk.ItemExists("ObjType") ? vChunk.GetString("ObjType") : ""
                                        };
                                        if (vChunk.ItemExists("NumVal")) v.NumberValue = vChunk.GetDouble("NumVal");
                                        if (vChunk.ItemExists("BoolVal")) v.BoolValue = vChunk.GetBoolean("BoolVal");
                                        if (vChunk.ItemExists("TxtVal")) v.TextValue = vChunk.GetString("TxtVal");
                                        if (vChunk.ItemExists("BundleJson")) v.BundleJson = vChunk.GetString("BundleJson");
                                        if (vChunk.ItemExists("SerializedXml")) v.SerializedXml = vChunk.GetString("SerializedXml");
                                        p.Variables.Add(v);
                                    }
                                    catch { }
                                }
                            }
                            Presets.Add(p);
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return base.Read(reader);
        }

        protected override void AppendAdditionalComponentMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalComponentMenuItems(menu);

            var suppressItem = new ToolStripMenuItem("Ocultar Cabos Padrão do Grasshopper na Seleção")
            {
                Checked = SuppressDefaultWires,
                ToolTipText = "Quando ativado (padrão), oculta completamente os cabos verdes padrão do Grasshopper ao clicar no Pill Preset Vault, mantendo apenas os cabos customizados estilo Galapagos."
            };
            suppressItem.Click += (s, e) =>
            {
                RecordUndoEvent("Alternar Ocultação de Cabos");
                SuppressDefaultWires = !SuppressDefaultWires;
                Grasshopper.Instances.ActiveCanvas?.Invalidate();
            };
            menu.Items.Add(suppressItem);

            var wireMenu = new ToolStripMenuItem("⚡ Conexão Oculta (Modo Wallacei / Hidden Wire)");
            var connectAllBtn = new ToolStripMenuItem("⚡ CONECTAR TODOS os Pills do Canvas com Cabos Ocultos (Recomendado para Wallacei)");
            connectAllBtn.Click += (s, e) =>
            {
                var doc = OnPingDocument();
                int c = PillHub.ConnectAllDocumentPillsHidden(doc);
                MessageBox.Show($"Sucesso! {c} canais foram conectados com cabos físicos invisíveis (Wire Display -> Hidden).\n\nO Wallacei agora possui sincronização sequencial perfeita garantida pelo Grasshopper!", "Pill Hidden Wire", MessageBoxButtons.OK, MessageBoxIcon.Information);
                ExpireSolution(true);
            };
            wireMenu.DropDownItems.Add(connectAllBtn);

            var disconnectAllBtn = new ToolStripMenuItem("🔌 DESCONECTAR TODOS os Cabos Ocultos do Canvas");
            disconnectAllBtn.Click += (s, e) =>
            {
                var doc = OnPingDocument();
                int c = PillHub.DisconnectAllDocumentPillsHidden(doc);
                MessageBox.Show($"Todos os {c} cabos ocultos foram desconectados. O Canvas voltou ao modo sem fio tradicional.", "Pill Hidden Wire", MessageBoxButtons.OK, MessageBoxIcon.Information);
                ExpireSolution(true);
            };
            wireMenu.DropDownItems.Add(disconnectAllBtn);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(wireMenu);
        }
    }

    public class PillVaultWireLinker : Grasshopper.GUI.Canvas.Interaction.GH_AbstractInteraction
    {
        private readonly PillPresetVaultAttributes _attr;
        private readonly PointF _startGrip;
        private PointF _currentPt;

        public PillVaultWireLinker(GH_Canvas canvas, PillPresetVaultAttributes attr, GH_CanvasMouseEvent e, PointF startGrip) : base(canvas, e, false)
        {
            _attr = attr;
            _startGrip = startGrip;
            _currentPt = startGrip;
            _attr.DraggingWirePoint = _currentPt;
        }

        public override GH_ObjectResponse RespondToMouseMove(GH_Canvas sender, GH_CanvasMouseEvent e)
        {
            _currentPt = e.CanvasLocation;
            _attr.DraggingWirePoint = _currentPt;
            sender.Invalidate();
            return GH_ObjectResponse.Handled;
        }

        public override GH_ObjectResponse RespondToMouseUp(GH_Canvas sender, GH_CanvasMouseEvent e)
        {
            _attr.DraggingWirePoint = null;

            var doc = sender.Document;
            if (doc != null)
            {
                IGH_DocumentObject hitObj = null;
                IGH_DocumentObject fallbackGroup = null;
                // Percorre do topo para o fundo (z-order inverso) e ignora grupos/anotações quando há um componente real sob o cursor
                for (int i = doc.Objects.Count - 1; i >= 0; i--)
                {
                    var obj = doc.Objects[i];
                    if (obj == null || obj == _attr.DocObject) continue;
                    if (obj is GH_Scribble || obj is GH_Markup) continue;
                    if (obj.Attributes != null && obj.Attributes.Bounds.Contains(e.CanvasLocation))
                    {
                        if (obj is GH_Group)
                        {
                            if (fallbackGroup == null) fallbackGroup = obj;
                            continue;
                        }
                        hitObj = obj;
                        break;
                    }
                }
                if (hitObj == null) hitObj = fallbackGroup;

                if (hitObj != null)
                {
                    bool isCtrl = (Control.ModifierKeys & Keys.Control) == Keys.Control;
                    if (isCtrl)
                    {
                        _attr.Vault.TargetGuids.Remove(hitObj.InstanceGuid);
                    }
                    else
                    {
                        if (!_attr.Vault.TargetGuids.Contains(hitObj.InstanceGuid))
                        {
                            _attr.Vault.RecordUndoEvent("Conectar Pilha");
                            _attr.Vault.TargetGuids.Add(hitObj.InstanceGuid);
                        }
                    }
                    _attr.Vault.ExpireSolution(true);
                }
            }

            sender.ActiveInteraction = null;
            sender.Invalidate();
            return GH_ObjectResponse.Handled;
        }

        public override GH_ObjectResponse RespondToKeyDown(GH_Canvas sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                _attr.DraggingWirePoint = null;
                sender.ActiveInteraction = null;
                sender.Invalidate();
                return GH_ObjectResponse.Handled;
            }
            return base.RespondToKeyDown(sender, e);
        }
    }

        public class PillPresetVaultAttributes : GH_ComponentAttributes
    {
        public PointF? DraggingWirePoint { get; set; } = null;
        private RectangleF _btnSaveNewBounds;
        private RectangleF _btnUpdateBounds;
        private RectangleF _pillCapsuleBounds;
        private RectangleF _badgeBounds;
        private RectangleF _btnPrevBounds;
        private RectangleF _btnNextBounds;
        private RectangleF _displayBounds;
        private RectangleF _ledBounds;

        public PillPresetVaultAttributes(PillPresetVault_Component owner) : base(owner)
        {
        }

        public PillPresetVault_Component Vault => Owner as PillPresetVault_Component;

        protected override void Layout()
        {
            Vault?.HideDefaultWires();
            base.Layout();
            float oldRight = Bounds.Right;
            RectangleF b = Bounds;
            b.Width = Math.Max(b.Width, 145f);
            b.Height += 46f; // Altura para barra de acoes e capsula Pill
            Bounds = b;

            // Alinha os parâmetros de saída na borda direita expandida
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

            // Linha 1: Barra de AÃ§Ãµes RÃ¡pidas [+ NOVA] e [SALVAR]
            float y0 = b.Bottom - 44f;
            float halfW = (b.Width - 12f) / 2f;
            _btnSaveNewBounds = new RectangleF(b.X + 4f, y0, halfW, 15f);
            _btnUpdateBounds = new RectangleF(b.X + 8f + halfW, y0, halfW, 15f);

            // Linha 2: CÃ¡psula Pill Estilizada (IdÃªntica ao Pill Transmitter / Pill Receiver)
            float y1 = b.Bottom - 25f;
            _pillCapsuleBounds = new RectangleF(b.X + 4f, y1, b.Width - 8f, 21f);

            // Sub-elementos da CÃ¡psula Pill:
            // 1. Badge [VAULT]
            _badgeBounds = new RectangleF(_pillCapsuleBounds.X + 3f, _pillCapsuleBounds.Y + 3f, 40f, _pillCapsuleBounds.Height - 6f);

            // 2. LED Luminoso de Status (Ã  direita)
            float ledSize = 7f;
            _ledBounds = new RectangleF(_pillCapsuleBounds.Right - ledSize - 6f, _pillCapsuleBounds.Y + (_pillCapsuleBounds.Height - ledSize) / 2f, ledSize, ledSize);

            // 3. Controles centrais de navegaÃ§Ã£o entre o Badge e o LED
            float contentLeft = _badgeBounds.Right + 3f;
            float contentRight = _ledBounds.Left - 4f;
            float contentW = Math.Max(20f, contentRight - contentLeft);

            _btnPrevBounds = new RectangleF(contentLeft, _pillCapsuleBounds.Y + 2f, 13f, _pillCapsuleBounds.Height - 4f);
            _btnNextBounds = new RectangleF(contentRight - 13f, _pillCapsuleBounds.Y + 2f, 13f, _pillCapsuleBounds.Height - 4f);
            _displayBounds = new RectangleF(contentLeft + 14f, _pillCapsuleBounds.Y + 2f, contentW - 28f, _pillCapsuleBounds.Height - 4f);
        }

        public override GH_ObjectResponse RespondToMouseDown(GH_Canvas sender, GH_CanvasMouseEvent e)
        {
            if (e.Button == MouseButtons.Left && Vault != null)
            {
                // 0. Clique e Arraste no Conector (Grip) de Hub / Pilhas para ligar no componente estilo Galapagos
                if (Vault.Params?.Input != null && Vault.Params.Input.Count > 0)
                {
                    var hubParam = Vault.Params.Input[0];
                    if (hubParam?.Attributes != null)
                    {
                        PointF grip = hubParam.Attributes.InputGrip;
                        float distSq = (e.CanvasLocation.X - grip.X) * (e.CanvasLocation.X - grip.X) + (e.CanvasLocation.Y - grip.Y) * (e.CanvasLocation.Y - grip.Y);
                        if (distSq <= 120f)
                        {
                            sender.ActiveInteraction = new PillVaultWireLinker(sender, this, e, grip);
                            return GH_ObjectResponse.Handled;
                        }
                    }
                }

                // 1. BotÃ£o [+ NOVA]
                if (_btnSaveNewBounds.Contains(e.CanvasLocation))
                {
                    PromptAndSaveNewVariant();
                    sender.Invalidate();
                    return GH_ObjectResponse.Handled;
                }

                // 2. BotÃ£o [SALVAR] (Sobrescrever Atual)
                if (_btnUpdateBounds.Contains(e.CanvasLocation))
                {
                    if (Vault.ActivePresetIndex >= 0 && Vault.ActivePresetIndex < Vault.Presets.Count)
                    {
                        Vault.OverwriteVariant(Vault.ActivePresetIndex);
                    }
                    else
                    {
                        PromptAndSaveNewVariant();
                    }
                    sender.Invalidate();
                    return GH_ObjectResponse.Handled;
                }

                // 3. BotÃ£o [<] Anterior
                if (_btnPrevBounds.Contains(e.CanvasLocation) && Vault.Presets.Count > 0)
                {
                    int next = Vault.ActivePresetIndex - 1;
                    if (next < 0) next = Vault.Presets.Count - 1;
                    Vault.ApplyVariant(next);
                    sender.Invalidate();
                    return GH_ObjectResponse.Handled;
                }

                // 4. BotÃ£o [>] PrÃ³ximo
                if (_btnNextBounds.Contains(e.CanvasLocation) && Vault.Presets.Count > 0)
                {
                    int next = Vault.ActivePresetIndex + 1;
                    if (next >= Vault.Presets.Count) next = 0;
                    Vault.ApplyVariant(next);
                    sender.Invalidate();
                    return GH_ObjectResponse.Handled;
                }

                // 5. Clique no Display central: se clicar no nome, abre o gerenciador de variantes
                if (_displayBounds.Contains(e.CanvasLocation))
                {
                    ShowPresetManagerDialog();
                    sender.Invalidate();
                    return GH_ObjectResponse.Handled;
                }
            }

            return base.RespondToMouseDown(sender, e);
        }

        public override GH_ObjectResponse RespondToMouseDoubleClick(GH_Canvas sender, GH_CanvasMouseEvent e)
        {
            ShowPresetManagerDialog();
            sender.Invalidate();
            return GH_ObjectResponse.Handled;
        }

        protected override void Render(GH_Canvas canvas, Graphics graphics, GH_CanvasChannel channel)
        {
            // 1. Canal de Fios: Desenhar os Cabos Estilo Galapagos Customizados
            if (channel == GH_CanvasChannel.Wires)
            {
                RenderGalapagosWires(canvas, graphics);

                // Se a supressao de cabos padrao estiver DESATIVADA pelo usuario, permite o comportamento normal do GH
                if (Vault != null && !Vault.SuppressDefaultWires)
                {
                    base.Render(canvas, graphics, channel);
                    return;
                }

                // Quando ativado (padrao = true):
                // NAO chama base.Render no canal Wires, impedindo que o Grasshopper desenhe o feixe de fios verdes ao selecionar o componente.
                // Repassa os fios apenas para outros inputs secundarios caso existam e nao estejam ocultos:
                if (Vault?.Params?.Input != null)
                {
                    for (int i = 0; i < Vault.Params.Input.Count; i++)
                    {
                        var param = Vault.Params.Input[i];
                        if (param == null || param.Attributes == null) continue;

                        // Hub / Parameters (i == 0) ou parametros com WireDisplay oculto sao 100% suprimidos
                        if (i == 0 || param.WireDisplay == GH_ParamWireDisplay.hidden)
                        {
                            continue;
                        }

                        param.Attributes.RenderToCanvas(canvas, GH_CanvasChannel.Wires);
                    }
                }
                return;
            }

            // 2. Renderizar Componente Base (para canais Objects, Overlay, etc.)
            if (channel == GH_CanvasChannel.Objects)
            {
                var _savedPivot = Pivot;
                Pivot = new PointF(Bounds.X + Bounds.Width / 2f, _savedPivot.Y);
                base.Render(canvas, graphics, channel);
                Pivot = _savedPivot;
            }
            else
            {
                base.Render(canvas, graphics, channel);
            }

            // 3. Canal de Objetos: Molduras nos parametros monitorados e Botoes UI
            if (channel == GH_CanvasChannel.Objects)
            {
                RenderGalapagosFrames(canvas, graphics);
                RenderVaultUI(canvas, graphics);
            }
        }

        private void RenderGalapagosWires(GH_Canvas canvas, Graphics graphics)
        {
            if (Vault == null || Vault.Params?.Input == null || Vault.Params.Input.Count == 0) return;

            var hubParam = Vault.Params.Input[0];
            if (hubParam?.Attributes == null) return;

            PointF anchor = hubParam.Attributes.InputGrip;
            Color baseWireColor = Color.FromArgb(220, 155, 89, 182);
            Color selectedWireColor = Color.FromArgb(255, 185, 115, 225);

            if (DraggingWirePoint.HasValue)
            {
                PointF cur = DraggingWirePoint.Value;
                float dx = Math.Abs(cur.X - anchor.X);
                float dy = Math.Abs(cur.Y - anchor.Y);
                PointF c1 = new PointF(anchor.X - Math.Max(25f, dx * 0.4f), anchor.Y);
                PointF c2 = new PointF(cur.X, cur.Y - Math.Max(25f, dy * 0.4f));

                using (var arrowCap = new AdjustableArrowCap(4.2f, 4.8f, true))
                using (var pen = new Pen(selectedWireColor, 2.6f) { CustomEndCap = arrowCap, DashStyle = DashStyle.Dash })
                {
                    graphics.DrawBezier(pen, anchor, c1, c2, cur);
                }
            }

            var doc = Vault.OnPingDocument();
            if (doc == null) return;

            foreach (var id in Vault.TargetGuids)
            {
                var obj = doc.FindObject(id, true);
                if (obj == null || obj.Attributes == null) continue;
                bool isTargetSelected = obj.Attributes.Selected;
                Color wireColor = (Selected || isTargetSelected) ? selectedWireColor : baseWireColor;
                DrawGalapagosArrowWire(graphics, anchor, obj.Attributes.Bounds, wireColor);
            }

            if (hubParam.Sources != null)
            {
                foreach (var src in hubParam.Sources)
                {
                    if (src == null || src.Attributes == null) continue;
                    var topObj = src.Attributes.GetTopLevel?.DocObject;
                    RectangleF tb = topObj != null ? topObj.Attributes.Bounds : src.Attributes.Bounds;
                    bool isSourceSelected = (topObj != null && topObj.Attributes != null && topObj.Attributes.Selected) || src.Attributes.Selected;
                    Color wireColor = (Selected || isSourceSelected) ? selectedWireColor : baseWireColor;
                    DrawGalapagosArrowWire(graphics, anchor, tb, wireColor);
                }
            }
        }

        public static void DrawGalapagosArrowWire(Graphics graphics, PointF anchor, RectangleF targetBounds, Color color)
        {
            PointF targetPt;
            if (anchor.Y < targetBounds.Top + 10f)
            {
                targetPt = new PointF(
                    Math.Max(targetBounds.Left + 15f, Math.Min(targetBounds.Right - 15f, anchor.X)),
                    targetBounds.Top
                );
            }
            else
            {
                targetPt = GH_GraphicsUtil.BoxClosestPoint(anchor, targetBounds);
            }

            float dx = Math.Abs(targetPt.X - anchor.X);
            float dy = Math.Abs(targetPt.Y - anchor.Y);

            PointF c1;
            PointF c2;

            if (anchor.Y < targetBounds.Top + 10f)
            {
                c1 = new PointF(anchor.X - Math.Max(25f, dx * 0.4f), anchor.Y);
                c2 = new PointF(targetPt.X, targetPt.Y - Math.Max(25f, dy * 0.5f));
            }
            else
            {
                c1 = new PointF(anchor.X - Math.Max(25f, dx * 0.4f), anchor.Y);
                c2 = new PointF(targetPt.X + Math.Max(25f, dx * 0.4f), targetPt.Y);
            }

            using (var arrowCap = new AdjustableArrowCap(4.5f, 5.2f, true))
            using (var pen = new Pen(color, 2.4f) { CustomEndCap = arrowCap })
            {
                graphics.DrawBezier(pen, anchor, c1, c2, targetPt);
            }
        }

        private void RenderGalapagosFrames(GH_Canvas canvas, Graphics graphics)
        {
            if (Vault == null) return;

            var monitored = Vault.GetMonitoredObjects();
            Color frameColor = Color.FromArgb(200, 155, 89, 182);

            using (var pen = new Pen(frameColor, 2.0f) { DashStyle = DashStyle.Dash })
            using (var brushBg = new SolidBrush(Color.FromArgb(20, frameColor)))
            {
                foreach (var obj in monitored)
                {
                    if (obj == null || obj.Attributes == null) continue;
                    RectangleF tb = obj.Attributes.Bounds;
                    tb.Inflate(5, 5);

                    graphics.FillRectangle(brushBg, tb.X, tb.Y, tb.Width, tb.Height);
                    graphics.DrawRectangle(pen, tb.X, tb.Y, tb.Width, tb.Height);

                    string tag = "[VAULT]";
                    using (var font = new Font("Arial", 6.0f, FontStyle.Bold))
                    using (var tagBrush = new SolidBrush(frameColor))
                    {
                        graphics.DrawString(tag, font, tagBrush, tb.X + 2, tb.Y - 10);
                    }
                }
            }
        }

        private void RenderVaultUI(GH_Canvas canvas, Graphics graphics)
        {
            if (Vault == null) return;

            var prevSmoothing = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            // -------------------------------------------------------------
            // 1. BARRA DE AÃ‡Ã•ES RÃPIDAS SUPERIOR: [+ NOVA] e [SALVAR]
            // -------------------------------------------------------------
            // A. BotÃ£o [+ NOVA]
            using (var pathNew = CreateRoundedRectangle(_btnSaveNewBounds, 3.5f))
            using (var brushNew = new SolidBrush(Color.FromArgb(37, 99, 235)))
            using (var penNew = new Pen(Color.FromArgb(96, 165, 250), 0.8f))
            {
                graphics.FillPath(brushNew, pathNew);
                graphics.DrawPath(penNew, pathNew);
            }
            using (var font = new Font("Segoe UI", 6.5f, FontStyle.Bold))
            using (var textBrush = new SolidBrush(Color.White))
            {
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                graphics.DrawString("+ NOVA", font, textBrush, _btnSaveNewBounds, sf);
            }

            // B. BotÃ£o [SALVAR]
            using (var pathUp = CreateRoundedRectangle(_btnUpdateBounds, 3.5f))
            using (var brushUp = new SolidBrush(Color.FromArgb(217, 119, 6)))
            using (var penUp = new Pen(Color.FromArgb(251, 191, 36), 0.8f))
            {
                graphics.FillPath(brushUp, pathUp);
                graphics.DrawPath(penUp, pathUp);
            }
            using (var font = new Font("Segoe UI", 6.5f, FontStyle.Bold))
            using (var textBrush = new SolidBrush(Color.White))
            {
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                graphics.DrawString("SALVAR", font, textBrush, _btnUpdateBounds, sf);
            }

            // -------------------------------------------------------------
            // 2. CÃPSULA PILL INFERIOR (IdÃªntica ao Pill Transmitter)
            // -------------------------------------------------------------
            Color themeColor = Color.FromArgb(147, 51, 234); // Roxo/Violeta do Vault

            // Fundo da cÃ¡psula com gradiente escuro e borda curva na cor tema
            using (var pathCapsule = CreateRoundedRectangle(_pillCapsuleBounds, 5.5f))
            {
                using (var bgBrush = new LinearGradientBrush(_pillCapsuleBounds, Color.FromArgb(28, 32, 38), Color.FromArgb(20, 24, 28), LinearGradientMode.Vertical))
                {
                    graphics.FillPath(bgBrush, pathCapsule);
                }
                using (var borderPen = new Pen(Color.FromArgb(180, themeColor), 1.2f))
                {
                    graphics.DrawPath(borderPen, pathCapsule);
                }
            }

            // A. Badge Colorido [VAULT]
            using (var badgePath = CreateRoundedRectangle(_badgeBounds, 3f))
            using (var badgeBrush = new SolidBrush(themeColor))
            {
                graphics.FillPath(badgeBrush, badgePath);
            }
            using (var badgeFont = new Font("Segoe UI", 6.8f, FontStyle.Bold))
            using (var badgeTextBrush = new SolidBrush(Color.White))
            {
                var sfBadge = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap
                };
                graphics.DrawString("VAULT", badgeFont, badgeTextBrush, _badgeBounds, sfBadge);
            }

            // B. Botões de Navegação [<] e [>] em vetor anti-aliased nítido
            using (var arrowBrush = new SolidBrush(Color.FromArgb(180, 195, 210)))
            {
                // Seta Esquerda (Anterior)
                float cxL = _btnPrevBounds.X + _btnPrevBounds.Width / 2f;
                float cyL = _btnPrevBounds.Y + _btnPrevBounds.Height / 2f;
                PointF[] ptsLeft = new PointF[]
                {
                    new PointF(cxL + 2.5f, cyL - 3.5f),
                    new PointF(cxL - 2.5f, cyL),
                    new PointF(cxL + 2.5f, cyL + 3.5f)
                };
                graphics.FillPolygon(arrowBrush, ptsLeft);

                // Seta Direita (Próximo)
                float cxR = _btnNextBounds.X + _btnNextBounds.Width / 2f;
                float cyR = _btnNextBounds.Y + _btnNextBounds.Height / 2f;
                PointF[] ptsRight = new PointF[]
                {
                    new PointF(cxR - 2.5f, cyR - 3.5f),
                    new PointF(cxR + 2.5f, cyR),
                    new PointF(cxR - 2.5f, cyR + 3.5f)
                };
                graphics.FillPolygon(arrowBrush, ptsRight);
            }

            // C. Display do Nome da Variante Ativa
            string activeName = (Vault.ActivePresetIndex >= 0 && Vault.ActivePresetIndex < Vault.Presets.Count)
                ? Vault.Presets[Vault.ActivePresetIndex].Name
                : "(Vazio)";

            using (var nameFont = new Font("Segoe UI", 7.2f, FontStyle.Bold))
            using (var nameBrush = new SolidBrush(Color.FromArgb(254, 240, 138)))
            {
                var sfName = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                    FormatFlags = StringFormatFlags.NoWrap
                };
                graphics.DrawString(activeName, nameFont, nameBrush, _displayBounds, sfName);
            }

            // D. LED Luminoso de Status (CÃ­rculo Verde / Ã‚mbar com Halo)
            Color ledColor = (Vault.Presets.Count > 0 && Vault.ActivePresetIndex >= 0)
                ? Color.FromArgb(34, 197, 94)  // Verde Esmeralda Online
                : Color.FromArgb(245, 158, 11); // Ã‚mbar Vazio

            using (var ledBrush = new SolidBrush(ledColor))
            using (var ledPen = new Pen(Color.FromArgb(200, 255, 255, 255), 0.8f))
            {
                graphics.FillEllipse(ledBrush, _ledBounds);
                graphics.DrawEllipse(ledPen, _ledBounds);
            }

            graphics.SmoothingMode = prevSmoothing;
        }

        private static GraphicsPath CreateRoundedRectangle(RectangleF rect, float radius)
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

        public void PromptAndSaveNewVariant()
        {
            if (Vault == null) return;

            using (var form = new Form())
            {
                form.Text = "Gravar / Sobrescrever Variante - Pill Preset Vault";
                form.Size = new Size(420, 210);
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;
                form.BackColor = Color.FromArgb(35, 35, 40);
                form.ForeColor = Color.White;
                form.Font = new Font("Segoe UI", 9f);

                string curActiveName = (Vault.ActivePresetIndex >= 0 && Vault.ActivePresetIndex < Vault.Presets.Count)
                    ? Vault.Presets[Vault.ActivePresetIndex].Name
                    : "";

                var lbl = new Label
                {
                    Text = "Nome da variante (digite novo ou escolha para sobrescrever):",
                    Location = new Point(16, 16),
                    AutoSize = true,
                    ForeColor = Color.FromArgb(200, 200, 200)
                };

                var cmb = new ComboBox
                {
                    Location = new Point(16, 42),
                    Width = 370,
                    BackColor = Color.FromArgb(50, 50, 55),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat,
                    DropDownStyle = ComboBoxStyle.DropDown
                };

                foreach (var p in Vault.Presets)
                {
                    cmb.Items.Add(p.Name);
                }

                // Sugere sempre um nome novo único para evitar sobrescrever acidentalmente a variante ativa ao clicar [+ NOVA]
                int nextNum = Vault.Presets.Count + 1;
                string suggested = $"Opcao_{nextNum}";
                while (Vault.Presets.Exists(p => p.Name.Equals(suggested, StringComparison.OrdinalIgnoreCase)))
                {
                    nextNum++;
                    suggested = $"Opcao_{nextNum}";
                }
                cmb.Text = suggested;

                var btnOverwrite = new Button
                {
                    Text = "Sobrescrever Atual",
                    Location = new Point(16, 110),
                    Width = 140,
                    Height = 32,
                    BackColor = Color.FromArgb(211, 84, 0),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat
                };
                btnOverwrite.Enabled = !string.IsNullOrEmpty(curActiveName);
                btnOverwrite.Click += (s, e) =>
                {
                    Vault.CaptureCurrentState(curActiveName);
                    form.DialogResult = DialogResult.OK;
                    form.Close();
                };

                var btnSaveNew = new Button
                {
                    Text = "Salvar com Nome",
                    Location = new Point(164, 110),
                    Width = 140,
                    Height = 32,
                    BackColor = Color.FromArgb(41, 128, 185),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat
                };
                btnSaveNew.Click += (s, e) =>
                {
                    string name = cmb.Text.Trim();
                    if (!string.IsNullOrEmpty(name))
                    {
                        Vault.CaptureCurrentState(name);
                    }
                    form.DialogResult = DialogResult.OK;
                    form.Close();
                };

                var btnCancel = new Button
                {
                    Text = "Cancelar",
                    Location = new Point(312, 110),
                    Width = 74,
                    Height = 32,
                    BackColor = Color.FromArgb(70, 70, 75),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat,
                    DialogResult = DialogResult.Cancel
                };

                form.Controls.Add(lbl);
                form.Controls.Add(cmb);
                form.Controls.Add(btnOverwrite);
                form.Controls.Add(btnSaveNew);
                form.Controls.Add(btnCancel);
                form.AcceptButton = btnSaveNew;
                form.CancelButton = btnCancel;

                form.ShowDialog();
            }
        }

        public void ShowPresetManagerDialog()
        {
            if (Vault == null) return;

            using (var form = new Form())
            {
                form.Text = "Cofre de Variantes (Pill Preset Vault) - Log e Gerenciador";
                form.Size = new Size(820, 460);
                form.StartPosition = FormStartPosition.CenterScreen;
                form.BackColor = Color.FromArgb(30, 30, 35);
                form.ForeColor = Color.White;
                form.Font = new Font("Segoe UI", 9f);

                // Cabecalho
                var lblHeader = new Label
                {
                    Text = $"Cofre de Variantes: {Vault.Presets.Count} variantes gravadas",
                    Dock = DockStyle.Top,
                    Height = 35,
                    Font = new Font("Segoe UI", 11f, FontStyle.Bold),
                    ForeColor = Color.FromArgb(0, 200, 255),
                    Padding = new Padding(12, 8, 0, 0)
                };

                // Grid de dados (apenas leitura e exclusao de linhas)
                var grid = new DataGridView
                {
                    Dock = DockStyle.Fill,
                    BackgroundColor = Color.FromArgb(40, 40, 45),
                    ForeColor = Color.Black,
                    ReadOnly = true,
                    AllowUserToAddRows = false,
                    AllowUserToDeleteRows = true,
                    SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                    MultiSelect = false,
                    AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                    RowHeadersVisible = false,
                    BorderStyle = BorderStyle.None
                };

                grid.Columns.Add("Name", "Nome da Variante");
                grid.Columns.Add("Date", "Data / Hora");
                grid.Columns.Add("Count", "Qtd Variaveis");
                grid.Columns.Add("Summary", "Resumo dos Valores Gravados");
                grid.Columns[0].FillWeight = 25;
                grid.Columns[1].FillWeight = 20;
                grid.Columns[2].FillWeight = 15;
                grid.Columns[3].FillWeight = 40;

                void PopulateGrid()
                {
                    grid.Rows.Clear();
                    for (int i = 0; i < Vault.Presets.Count; i++)
                    {
                        var p = Vault.Presets[i];
                        string marker = (i == Vault.ActivePresetIndex) ? " [ATIVA]" : "";
                        grid.Rows.Add(p.Name + marker, p.Timestamp.ToString("dd/MM/yyyy HH:mm:ss"), p.Variables.Count, p.GetSummary());
                    }
                }
                PopulateGrid();

                // Painel de botoes
                var pnlBottom = new Panel
                {
                    Dock = DockStyle.Bottom,
                    Height = 50,
                    BackColor = Color.FromArgb(25, 25, 30)
                };

                var btnDelete = new Button
                {
                    Text = "Excluir Linha Selecionada",
                    Location = new Point(12, 10),
                    Size = new Size(180, 30),
                    BackColor = Color.FromArgb(192, 57, 43),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat
                };
                btnDelete.Click += (s, e) =>
                {
                    if (grid.SelectedRows.Count > 0)
                    {
                        int selIdx = grid.SelectedRows[0].Index;
                        if (selIdx >= 0 && selIdx < Vault.Presets.Count)
                        {
                            var pName = Vault.Presets[selIdx].Name;
                            if (MessageBox.Show($"Tem certeza que deseja excluir a variante '{pName}'?", "Confirmar Exclusao", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                            {
                                Vault.DeleteVariant(selIdx);
                                PopulateGrid();
                            }
                        }
                    }
                };

                var btnApply = new Button
                {
                    Text = "Aplicar Variante no Canvas",
                    Location = new Point(202, 10),
                    Size = new Size(160, 30),
                    BackColor = Color.FromArgb(39, 174, 96),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat
                };
                btnApply.Click += (s, e) =>
                {
                    if (grid.SelectedRows.Count > 0)
                    {
                        int selIdx = grid.SelectedRows[0].Index;
                        if (selIdx >= 0 && selIdx < Vault.Presets.Count)
                        {
                            Vault.ApplyVariant(selIdx);
                            PopulateGrid();
                            form.Close();
                        }
                    }
                };

                var btnOverwrite = new Button
                {
                    Text = "Sobrescrever Selecionada",
                    Location = new Point(372, 10),
                    Size = new Size(175, 30),
                    BackColor = Color.FromArgb(211, 84, 0),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat
                };
                btnOverwrite.Click += (s, e) =>
                {
                    if (grid.SelectedRows.Count > 0)
                    {
                        int selIdx = grid.SelectedRows[0].Index;
                        if (selIdx >= 0 && selIdx < Vault.Presets.Count)
                        {
                            var pName = Vault.Presets[selIdx].Name;
                            if (MessageBox.Show($"Deseja sobrescrever a variante '{pName}' com os valores atuais do Canvas?", "Confirmar Sobrescrita", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                            {
                                Vault.CaptureCurrentState(pName);
                                PopulateGrid();
                            }
                        }
                    }
                };

                var btnAdd = new Button
                {
                    Text = "+ Nova Variante",
                    Location = new Point(557, 10),
                    Size = new Size(130, 30),
                    BackColor = Color.FromArgb(41, 128, 185),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat
                };
                btnAdd.Click += (s, e) =>
                {
                    PromptAndSaveNewVariant();
                    PopulateGrid();
                };

                var btnClose = new Button
                {
                    Text = "Fechar",
                    Location = new Point(697, 10),
                    Size = new Size(90, 30),
                    BackColor = Color.FromArgb(60, 60, 65),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat,
                    DialogResult = DialogResult.Cancel
                };

                pnlBottom.Controls.Add(btnDelete);
                pnlBottom.Controls.Add(btnApply);
                pnlBottom.Controls.Add(btnOverwrite);
                pnlBottom.Controls.Add(btnAdd);
                pnlBottom.Controls.Add(btnClose);

                form.Controls.Add(grid);
                form.Controls.Add(lblHeader);
                form.Controls.Add(pnlBottom);

                form.ShowDialog();
            }
        }
    }

    /// <summary>
    /// Remove metadados estruturais de parâmetros, fios e posição de um GH_LooseChunk antes de chamar
    /// IGH_Component.Read em um componente vivo no canvas, preservando 100% do estado interno (ex.: GlauxStudioStateJson).
    /// </summary>
    internal static class PillVaultChunkSanitizer
    {
        private static readonly string[] ChunksToStrip =
        {
            "ParameterData",
            "Attributes",
            "param_input",
            "param_output"
        };

        private static readonly string[] ItemsToStrip =
        {
            "InstanceGuid",
            "Name",
            "NickName",
            "Description",
            "Hidden",
            "Locked"
        };

        public static void SanitizeForLiveRestore(GH_LooseChunk chunk)
        {
            if (chunk == null) return;

            // Nota: chunk.Chunks e chunk.Items retornam cópias em GH_IO; é obrigatório usar RemoveChunk / RemoveItem!
            var chunksSnap = chunk.Chunks;
            if (chunksSnap != null)
            {
                foreach (var sub in chunksSnap)
                {
                    if (sub == null) continue;
                    foreach (var name in ChunksToStrip)
                    {
                        if (string.Equals(sub.Name, name, StringComparison.OrdinalIgnoreCase))
                        {
                            chunk.RemoveChunk(sub);
                            break;
                        }
                    }
                }
            }

            var itemsSnap = chunk.Items;
            if (itemsSnap != null)
            {
                foreach (var it in itemsSnap)
                {
                    if (it == null) continue;
                    foreach (var name in ItemsToStrip)
                    {
                        if (string.Equals(it.Name, name, StringComparison.OrdinalIgnoreCase))
                        {
                            if (it.HasIndex) chunk.RemoveItem(it.Name, it.Index);
                            else chunk.RemoveItem(it.Name);
                            break;
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Resolve o índice de variante a partir da entrada genérica 'Select Variant' (Sel),
    /// suportando GH_Integer, GH_Number, GH_String, GH_ObjectWrapper, int/double/string e busca por nome ou índice.
    /// </summary>
    internal static class PillVaultSelectionResolver
    {
        public static int ResolveIndex(object rawSel, IReadOnlyList<string> presetNames, out string normalizedKey)
        {
            normalizedKey = null;
            if (rawSel == null || presetNames == null || presetNames.Count == 0) return -1;

            // Desembrulha GH_ObjectWrapper recursivamente
            while (rawSel is GH_ObjectWrapper wrap && wrap.Value != null && !ReferenceEquals(wrap.Value, rawSel))
                rawSel = wrap.Value;

            if (rawSel is GH_Integer ghInt)
            {
                normalizedKey = "I:" + ghInt.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return (ghInt.Value >= 0 && ghInt.Value < presetNames.Count) ? ghInt.Value : -1;
            }
            if (rawSel is GH_Number ghNum)
            {
                int idx = (int)Math.Round(ghNum.Value);
                normalizedKey = "I:" + idx.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return (idx >= 0 && idx < presetNames.Count) ? idx : -1;
            }
            if (rawSel is int iVal)
            {
                normalizedKey = "I:" + iVal.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return (iVal >= 0 && iVal < presetNames.Count) ? iVal : -1;
            }
            if (rawSel is double dVal)
            {
                int idx = (int)Math.Round(dVal);
                normalizedKey = "I:" + idx.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return (idx >= 0 && idx < presetNames.Count) ? idx : -1;
            }

            string text = null;
            if (rawSel is GH_String ghStr) text = ghStr.Value;
            else if (rawSel is string s) text = s;
            else if (rawSel is IGH_Goo goo)
            {
                if (goo.CastTo(out int castInt))
                {
                    normalizedKey = "I:" + castInt.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return (castInt >= 0 && castInt < presetNames.Count) ? castInt : -1;
                }
                text = goo.ToString();
            }
            else
            {
                text = rawSel.ToString();
            }

            text = (text ?? "").Trim();
            if (text.Length == 0) return -1;
            normalizedKey = "S:" + text;

            // 1. Correspondência exata por nome (case-insensitive)
            for (int k = 0; k < presetNames.Count; k++)
            {
                if (string.Equals(presetNames[k]?.Trim(), text, StringComparison.OrdinalIgnoreCase))
                    return k;
            }

            // 2. Fallback: texto numérico ("0", "1", "2"...)
            if (int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsedIdx))
            {
                if (parsedIdx >= 0 && parsedIdx < presetNames.Count) return parsedIdx;
            }
            if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsedDbl))
            {
                int idx = (int)Math.Round(parsedDbl);
                if (idx >= 0 && idx < presetNames.Count) return idx;
            }

            return -1;
        }
    }

    /// <summary>
    /// Gera resumo legível + hash curto do estado serializado de componentes (ex.: Estúdio de Teatro 3D)
    /// para o usuário conferir instantaneamente se duas variantes salvas realmente diferem.
    /// </summary>
    internal static class PillVaultComponentSummary
    {
        public static string FormatComponentTag(string objectName, string serializedXml)
        {
            string name = string.IsNullOrWhiteSpace(objectName) ? "Pilha" : objectName;
            if (string.IsNullOrEmpty(serializedXml))
                return $"{name} [Pilha vazia!]";

            // Extrai assinatura estável apenas do estado interno (ignorando metadados de XML)
            string core = serializedXml;
            string studioInfo = TryExtractTheaterStudioSnippet(serializedXml, out string studioJson);
            if (!string.IsNullOrEmpty(studioJson)) core = studioJson;

            string hash = ComputeShortHash(core);
            if (!string.IsNullOrEmpty(studioInfo))
                return $"{name} [{studioInfo} · #{hash}]";

            return $"{name} [Pilha #{hash}]";
        }

        private static string TryExtractTheaterStudioSnippet(string xml, out string json)
        {
            json = null;
            if (string.IsNullOrEmpty(xml) || xml.IndexOf("GlauxStudioStateJson", StringComparison.Ordinal) < 0)
                return null;

            try
            {
                var chunk = new GH_LooseChunk("ComponentState");
                chunk.Deserialize_Xml(xml);
                string s = null;
                if (!chunk.TryGetString("GlauxStudioStateJson", ref s) || string.IsNullOrWhiteSpace(s))
                    return null;
                json = s;

                var parts = new List<string>();
                string filas = ExtractJsonScalar(s, "QuantidadeFilas");
                string boca = ExtractJsonScalar(s, "LarguraBocaCena");
                string balc = ExtractJsonScalar(s, "TemBalcao");
                string trechos = ExtractJsonScalar(s, "TrechosPlateia");

                if (!string.IsNullOrEmpty(filas)) parts.Add($"{filas}f");
                if (!string.IsNullOrEmpty(boca)) parts.Add($"boca {boca}m");
                if (string.Equals(balc, "true", StringComparison.OrdinalIgnoreCase)) parts.Add("c/balc");
                if (!string.IsNullOrEmpty(trechos)) parts.Add($"{trechos}tr");

                return parts.Count > 0 ? string.Join(" · ", parts) : null;
            }
            catch
            {
                return null;
            }
        }

        private static string ExtractJsonScalar(string json, string key)
        {
            string token = "\"" + key + "\"";
            int idx = json.IndexOf(token, StringComparison.Ordinal);
            if (idx < 0) return null;
            int colon = json.IndexOf(':', idx + token.Length);
            if (colon < 0) return null;
            int i = colon + 1;
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i >= json.Length) return null;
            int start = i;
            if (json[i] == '"')
            {
                start = i + 1;
                int end = json.IndexOf('"', start);
                return end > start ? json.Substring(start, end - start) : null;
            }
            while (i < json.Length && json[i] != ',' && json[i] != '}' && json[i] != ']' && !char.IsWhiteSpace(json[i])) i++;
            return i > start ? json.Substring(start, i - start) : null;
        }

        private static string ComputeShortHash(string text)
        {
            unchecked
            {
                uint h = 2166136261u;
                for (int i = 0; i < text.Length; i++)
                {
                    h ^= text[i];
                    h *= 16777619u;
                }
                return (h & 0xFFFFu).ToString("X4");
            }
        }
    }
}