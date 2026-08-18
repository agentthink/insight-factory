using VisionForge.Plc;
using Xunit;

namespace VisionForge.Tests;

public sealed class PlcStorageTests
{
    [Fact]
    public void External_change_after_load_is_not_overwritten()
    {
        string dir = Path.Combine(Path.GetTempPath(), "plc-storage-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new PlcStorageService(dir);
            var definition = new PlcConnectionDefinition(PlcBrand.InovanceH5uEasy, "127.0.0.1", 502);
            storage.SaveConnection(definition);
            storage.Load();
            File.WriteAllText(Path.Combine(dir, "connection.json"), "{}");
            Assert.Throws<IOException>(() => storage.SaveConnection(definition));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
