using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class AppLogTests
{
    [Fact]
    public void WriteOnce_logs_each_key_once()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd_log_" + Guid.NewGuid().ToString("N"));
        var old = AppLog.Directory;
        try
        {
            AppLog.Directory = dir;
            var key = "k-" + Guid.NewGuid().ToString("N");
            AppLog.WriteOnce(key, "первая ошибка");
            AppLog.WriteOnce(key, "первая ошибка");
            AppLog.WriteOnce(key + "-2", "другая ошибка");
            var text = string.Join("\n", Directory.GetFiles(dir, "*.log").Select(ReadShared));
            Assert.Single(text.Split('\n').Where(l => l.Contains("первая ошибка")));
            Assert.Contains("другая ошибка", text);
        }
        finally { AppLog.Directory = old; try { Directory.Delete(dir, true); } catch { } }
    }

    // Другие тесты могут писать в журнал в этот же момент, поэтому читаем без блокировки файла.
    static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }
}
