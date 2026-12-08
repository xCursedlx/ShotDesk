using System.Text.Json;
using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Правки по итогам общего аудита: ручные значения в файлах данных, чтение занятого файла, клавиши HAD.</summary>
public class SafetyRepairTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_sd73_" + Guid.NewGuid().ToString("N"));
    public SafetyRepairTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Hand_edited_zero_intervals_are_repaired_on_load()
    {
        var path = Path.Combine(_dir, "settings.json");
        var s = new Settings { RootFolder = _dir };
        s.CameraCheckMinutes = 0; s.CameraRetryMinutes = -3; s.ToastSeconds = 0; s.SoundVolume = 900; s.SoonMinutes = 0;
        s.DefaultDutyIntervalMin = 0; s.DefaultDutyToleranceMin = 9; s.DefaultDutyDurationMin = 0;
        File.WriteAllText(path, JsonSerializer.Serialize(s, JsonDefaults.Options));

        var loaded = Settings.LoadOrCreate(path);

        Assert.True(loaded.CameraCheckMinutes >= 1);
        Assert.True(loaded.CameraRetryMinutes >= 1);
        Assert.True(loaded.ToastSeconds >= 1);
        Assert.Equal(100, loaded.SoundVolume);
        Assert.True(loaded.SoonMinutes is >= 1 and <= 60);
        Assert.True(loaded.DefaultDutyIntervalMin >= 1);
        Assert.True(loaded.DefaultDutyToleranceMin < loaded.DefaultDutyIntervalMin);
        Assert.True(loaded.DefaultDutyDurationMin is >= 1 and <= 720);
    }

    [Fact]
    public void Duty_with_zero_interval_in_schedule_file_is_repaired()
    {
        var s = new Settings { RootFolder = _dir };
        var path = Path.Combine(_dir, "schedule.json");
        var st = new ScheduleStore(path, s);
        var d = st.AddDuty(DateTime.Parse("2026-11-10 20:00"), DateTime.Parse("2026-11-10 21:00"));
        d.IntervalMin = 0; d.ToleranceMin = -2;
        st.Save();

        var again = new ScheduleStore(path, s);
        var duty = Assert.Single(again.Data.Duties);
        Assert.True(duty.IntervalMin >= 1);
        Assert.True(duty.ToleranceMin >= 0);
        // раньше здесь было деление на ноль
        var layout = DutyScheduler.Layout(duty, DateTime.Parse("2026-11-10 20:30"));
        Assert.True(layout.Active.Count > 0);
    }

    /// <summary>Файл настроек занят на мгновение: это не «повреждение», его не откладывают в .bad и не заменяют копией.</summary>
    [Fact]
    public void Briefly_locked_file_is_read_after_retry_not_treated_as_corrupt()
    {
        var path = Path.Combine(_dir, "data.json");
        File.WriteAllText(path, "{\"a\":1}");
        File.WriteAllText(path + ".bak", "{\"a\":2}");
        var gate = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = new Thread(() => { Thread.Sleep(100); gate.Dispose(); }) { IsBackground = true };   // свой поток: пул под нагрузкой параллельных тестов мог запустить задачу поздно
        release.Start();

        var v = DataRecovery.LoadJson<Dictionary<string, int>>(path, "Тест");
        release.Join();

        Assert.NotNull(v);
        Assert.Equal(1, v!["a"]);
        Assert.Empty(Directory.GetFiles(_dir, "*.bad-*"));
    }

    [Fact]
    public void Place_hotkey_equal_to_had_step_key_is_rejected_only_for_had()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root"), Department = Department.HAD };
        var vm = new SettingsVM(s, Path.Combine(_dir, "settings.json"), null);
        Assert.Equal("", vm.Validate());
        vm.HotkeyCity = s.HadStepNextKey;
        Assert.Contains("HAD", vm.Validate());

        var other = new Settings { RootFolder = Path.Combine(_dir, "root"), Department = Department.PM };
        var vm2 = new SettingsVM(other, Path.Combine(_dir, "settings2.json"), null);
        vm2.HotkeyCity = other.HadStepNextKey;
        Assert.DoesNotContain("HAD", vm2.Validate());
    }

    [Fact]
    public async Task Failed_download_leaves_no_partial_installer()
    {
        var folder = Path.Combine(_dir, "upd");
        var info = new UpdateInfo(new Version(9, 9, 9), Path.Combine(_dir, "missing", "ShotDesk_Setup_9.9.9.exe"), "", "00");
        var failed = false;
        try { await UpdateDownloader.DownloadAsync(new HttpClient(), info, folder, default, ""); }
        catch (Exception) { failed = true; }
        Assert.True(failed);
        Assert.Empty(Directory.GetFiles(folder, "ShotDesk_Setup_*.exe"));
    }

    sealed class DotFake : IRecognizer
    {
        public Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default) =>
            Task.FromResult(new FrameAnalysis(Array.Empty<string>(), true, false, 9036, null, false));   // плашка есть, индикатора нет (закрыт планшетом)
    }

    /// <summary>Реальные кадры рации: на шаге «Онлайн» планшет закрывает индикатор записи, и кадр не должен уходить «На проверку» как «камера выключена».</summary>
    [Fact]
    public async Task Radio_online_frame_with_hidden_rec_dot_is_not_sent_to_review()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root"), Department = Department.HAD, VerifyBodycamRunning = true, VerifyRecordingDot = true };
        var store = new ScheduleStore(Path.Combine(_dir, "schedule.json"), s);
        var now = DateTime.Parse("2026-11-10 20:20");
        var e = store.StartHad(HadKind.Radio, now.AddMinutes(-4));
        store.AddHadPerson(e, "Иван", now.AddMinutes(-3));   // шаг 0 = «Онлайн»
        var pipe = new ShotPipeline(s, new AppState(), new DotFake(), store);

        var r = await pipe.ProcessAsync(new byte[] { 1, 2, 3 }, Place.City, now);
        Assert.False(r.Plan.IsReview, r.Plan.ReviewReason);
        Assert.Contains("Рация", r.SavedPaths[0]);

        // на шаге «Вызов» индикатор должен быть виден: без него кадр по-прежнему отклоняется
        store.SetHadStep(e, 1);
        var r2 = await pipe.ProcessAsync(new byte[] { 1, 2, 3 }, Place.City, now.AddSeconds(30));
        Assert.True(r2.Plan.IsReview);
    }
}
