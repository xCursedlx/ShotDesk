using System.IO;
using System.Media;
using System.Threading.Tasks;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>Воспроизведение сигналов: звук собирается в памяти (SoundSynth), файлов не нужно.</summary>
public static class SoundBank
{
    public static void Play(SoundId id, int volumePercent)
    {
        if (volumePercent <= 0) return;
        var wav = SoundSynth.Build(id, volumePercent);
        Task.Run(() =>
        {
            try
            {
                using var ms = new MemoryStream(wav);
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch (Exception ex) { AppLog.Write("Звук не воспроизведён: " + ex.Message); }
        });
    }

    /// <summary>Какой сигнал выбран для карточки (null — без звука).</summary>
    public static SoundId? For(ReminderKind kind, Settings s) => s.SoundFor(SoundEvents.For(kind));
}
