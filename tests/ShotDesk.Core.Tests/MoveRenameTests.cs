using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Кадр из «На проверку», перенесённый в брифинг, дежурство или событие, получает подпись нового места.</summary>
public class MoveRenameTests
{
    [Fact]
    public void Review_label_is_replaced_other_names_kept()
    {
        var s = new Settings { RootFolder = Path.GetTempPath() };
        var m = new MoveService(s, Path.Combine(Path.GetTempPath(), "j-" + Guid.NewGuid().ToString("N") + ".json"));
        Assert.Equal("2026-11-18_17-40-00_Брифинг_Город.png", m.RetargetName("2026-11-18_17-40-00_Проверка_Город.png", "Брифинг"));
        // кадр с действием, побывавший на проверке: имя хранит действие — не трогаем
        Assert.Equal("2026-11-18_17-40-00_ПМП_Город_Проверка.png", m.RetargetName("2026-11-18_17-40-00_ПМП_Город_Проверка.png", "Брифинг"));
        // своё имя без времени — не трогаем
        Assert.Equal("a.png", m.RetargetName("a.png", "Брифинг"));
    }
}
