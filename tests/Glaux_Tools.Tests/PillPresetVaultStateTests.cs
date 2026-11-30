using System;
using Buraqueira_Tools;
using GH_IO.Serialization;
using Grasshopper.Kernel.Types;
using Xunit;

namespace Glaux_Tools.Tests
{
    public class PillPresetVaultStateTests
    {
        [Fact]
        public void SanitizeForLiveRestore_StripsParameterDataAndAttributes_PreservingStudioStateJson()
        {
            var chunk = new GH_LooseChunk("ComponentState");
            chunk.SetGuid("InstanceGuid", Guid.NewGuid());
            chunk.SetString("Name", "Estúdio de Teatro 3D");
            chunk.SetString("NickName", "Estudio3D");
            chunk.SetBoolean("Hidden", false);
            chunk.SetBoolean("Locked", false);
            chunk.SetString("GlauxStudioStateJson", "{\"Preset\":\"medio_balcao\",\"TrechosPlateia\":5}");

            var attr = chunk.CreateChunk("Attributes");
            attr.SetDouble("PivotX", 250.0);
            attr.SetDouble("PivotY", 120.0);

            var paramData = chunk.CreateChunk("ParameterData");
            paramData.SetInt32("InputCount", 6);
            paramData.SetInt32("OutputCount", 10);
            var out0 = paramData.CreateChunk("OutputParam", 0);
            out0.SetGuid("InstanceGuid", Guid.NewGuid());

            var legacyIn = chunk.CreateChunk("param_input", 0);
            legacyIn.SetInt32("SourceCount", 1);

            var customSub = chunk.CreateChunk("CustomSubState");
            customSub.SetInt32("Version", 2);

            // Simula round-trip XML de uma variante gravada em um arquivo .gh antigo
            string xml = chunk.Serialize_Xml();
            var restored = new GH_LooseChunk("ComponentState");
            restored.Deserialize_Xml(xml);

            PillVaultChunkSanitizer.SanitizeForLiveRestore(restored);

            // Chunks estruturais que desconectam fios ou teleportam o componente foram removidos
            Assert.False(restored.ChunkExists("ParameterData"));
            Assert.False(restored.ChunkExists("Attributes"));
            Assert.False(restored.ChunkExists("param_input", 0));
            Assert.False(restored.ItemExists("InstanceGuid"));
            Assert.False(restored.ItemExists("NickName"));
            Assert.False(restored.ItemExists("Hidden"));

            // Estado interno do Estúdio e subchunks customizados permanecem 100% intactos
            string studioJson = null;
            Assert.True(restored.TryGetString("GlauxStudioStateJson", ref studioJson));
            Assert.Contains("\"TrechosPlateia\":5", studioJson);
            Assert.True(restored.ChunkExists("CustomSubState"));
            Assert.Equal(2, restored.FindChunk("CustomSubState").GetInt32("Version"));
        }

        [Fact]
        public void SelectionResolver_HandlesGhIntegerNumberStringWrapperAndNames()
        {
            var presets = new[] { "Opcao_1", "Teatro_Grande", "0_Especial" };

            Assert.Equal(1, PillVaultSelectionResolver.ResolveIndex(new GH_Integer(1), presets, out var k1));
            Assert.Equal("I:1", k1);

            Assert.Equal(2, PillVaultSelectionResolver.ResolveIndex(new GH_Number(2.0), presets, out var k2));
            Assert.Equal("I:2", k2);

            Assert.Equal(1, PillVaultSelectionResolver.ResolveIndex(new GH_String("  teatro_grande "), presets, out _));
            Assert.Equal(1, PillVaultSelectionResolver.ResolveIndex(new GH_String("1"), presets, out _));
            Assert.Equal(2, PillVaultSelectionResolver.ResolveIndex(new GH_String("0_Especial"), presets, out _));
            Assert.Equal(0, PillVaultSelectionResolver.ResolveIndex(new GH_ObjectWrapper(new GH_Integer(0)), presets, out _));
            Assert.Equal(-1, PillVaultSelectionResolver.ResolveIndex(new GH_Integer(9), presets, out _));
        }

        [Fact]
        public void ComponentSummary_DistinguishesDifferentStudioStates()
        {
            var c1 = new GH_LooseChunk("ComponentState");
            c1.SetString("GlauxStudioStateJson", "{\"QuantidadeFilas\":12,\"LarguraBocaCena\":9.5,\"TemBalcao\":false,\"TrechosPlateia\":3}");

            var c2 = new GH_LooseChunk("ComponentState");
            c2.SetString("GlauxStudioStateJson", "{\"QuantidadeFilas\":22,\"LarguraBocaCena\":14,\"TemBalcao\":true,\"TrechosPlateia\":5}");

            string tag1 = PillVaultComponentSummary.FormatComponentTag("Estudio3D", c1.Serialize_Xml());
            string tag2 = PillVaultComponentSummary.FormatComponentTag("Estudio3D", c2.Serialize_Xml());

            Assert.Contains("12f", tag1);
            Assert.Contains("boca 9.5m", tag1);
            Assert.Contains("22f", tag2);
            Assert.Contains("c/balc", tag2);
            Assert.NotEqual(tag1, tag2);
        }
    }
}
