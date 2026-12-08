using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Настройки, записанные более новой версией: незнакомое поле не сбрасывает все остальные.</summary>
public class SettingsForwardCompatTests
{
    [Fact]
    public void Unknown_enum_values_keep_the_rest_of_settings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sdfc_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            var s = new Settings { Rank = 10, RootFolder = @"C:\Shots", OnlyWhenGameFocused = false };
            s.Sounds[SoundEvent.Saved] = SoundId.Marimba;
            s.Save(path);
            // как будто файл записала будущая версия: новый вид карточки и новая сортировка
            var text = File.ReadAllText(path)
                .Replace("\"Sounds\": {", "\"Sounds\": {\n    \"FutureCard\": \"Bell\",")
                .Replace("\"ThumbSort\": \"Time\"", "\"ThumbSort\": \"FutureSort\"");
            File.WriteAllText(path, text);

            var loaded = Settings.LoadOrCreate(path);
            Assert.Equal(10, loaded.Rank);
            Assert.Equal(@"C:\Shots", loaded.RootFolder);
            Assert.False(loaded.OnlyWhenGameFocused);
            Assert.Equal(SoundId.Marimba, loaded.Sounds[SoundEvent.Saved]);    // понятные звуки сохранились
            Assert.Equal(ThumbSort.Time, loaded.ThumbSort);                    // непонятное — по умолчанию
            Assert.Empty(Directory.GetFiles(dir, "settings.json.bad-*"));      // файл не объявлен повреждённым
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
