using System;
using Buraqueira_Tools;
using GH_IO.Serialization;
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
    }
}
