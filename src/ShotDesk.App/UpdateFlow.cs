using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using ShotDesk.Core;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Обновление программы: проверка новой версии, вопрос пользователю, скачивание установщика с запасным источником и его запуск.
/// Вынесено из App, чтобы логика обновления лежала в одном месте и не мешалась с запуском окон.</summary>
public sealed class UpdateFlow
{
    readonly MainViewModel _vm;
    readonly Settings _settings;
    readonly string _settingsPath;
    readonly bool _startedInTray;
    readonly Dispatcher _dispatcher;
    readonly Action _exit;
    readonly Action<string, string> _balloon;

    public UpdateFlow(MainViewModel vm, Settings settings, string settingsPath, bool startedInTray,
                      Dispatcher dispatcher, Action exit, Action<string, string> balloon)
    {
        _vm = vm; _settings = settings; _settingsPath = settingsPath; _startedInTray = startedInTray;
        _dispatcher = dispatcher; _exit = exit; _balloon = balloon;
    }

    static readonly System.Net.Http.HttpClient UpdateHttp = CreateHttp();
    static System.Net.Http.HttpClient CreateHttp()
    {
        var c = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("ShotDesk-updater");
        return c;
    }

    public static Version CurrentVersion()
    {
        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        if (v == null) return new Version(0, 0, 0);
        return v.Revision > 0 ? new Version(v.Major, v.Minor, Math.Max(0, v.Build), v.Revision)   // 1.5.4.1 не должна превращаться в 1.5.4
                              : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    const string FakeUpdateUrl = "fake://preview";

    /// <summary>Подключает проверку и установку обновлений к главной модели: кнопка «Версия X: обновить», вопрос при запуске, скачивание и запуск установщика.</summary>
    public void Configure()
    {
        var vm = _vm; var settings = _settings; var settingsPath = _settingsPath; var startedInTray = _startedInTray;
        // Проверка вида кнопки в тестовой сборке, где обновлений нет: перед запуском задайте $env:SHOTDESK_FAKE_UPDATE = "9.9.9".
        if (Version.TryParse(Environment.GetEnvironmentVariable("SHOTDESK_FAKE_UPDATE"), out var fakeVersion))
            vm.PreviewUpdate(new UpdateInfo(fakeVersion, FakeUpdateUrl, "Проверка кнопки обновления: ничего не скачивается и не устанавливается."));

        vm.FetchUpdate = async src =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return await UpdateChecker.CheckAnyAsync(UpdateHttp, UpdateSources.WithFallback(UpdateSources.Split(src)), CurrentVersion(), cts.Token);
        };

        bool installing = false;
        async void Install(UpdateInfo info)
        {
            if (installing) { vm.ShowStatus("Обновление уже скачивается…"); return; }
            installing = true;
            if (info.DownloadUrl == FakeUpdateUrl)      // тестовое обновление: только показываем ход, ничего не качаем и не ставим
            {
                try
                {
                    for (int i = 0; i <= 100; i += 5)
                    {
                        vm.SetUpdateProgress($"{i}%");
                        vm.ShowStatus($"Скачиваю обновление: {i}% (проверка)");
                        await Task.Delay(250);
                    }
                    vm.ShowStatus("Проверка кнопки обновления закончена: установщик не запускался.");
                }
                finally { vm.SetUpdateProgress(null); installing = false; }
                return;
            }
            try
            {
                vm.ShowStatus("Скачиваю обновление…");
                vm.SetUpdateProgress("0%");
                // ссылка Яндекс Диска живёт недолго: перед скачиванием ищем заново
                var sources = UpdateSources.WithFallback(UpdateSources.Split(UpdateSources.Effective(settings)));
                var results = await UpdateChecker.CheckAllAsync(UpdateHttp, sources, new Version(0, 0, 0));
                var fresh = results.Where(r => r.Info != null).Select(r => r.Info!).OrderByDescending(i => i.Version).FirstOrDefault() ?? info;
                if (fresh.Version != info.Version)      // за время вопроса вышла другая версия: ставится только та, о которой спросили
                {
                    var freshNotes = string.IsNullOrWhiteSpace(fresh.Notes) ? "" : "\n\n" + fresh.Notes;
                    if (!Dialogs.Confirm($"Установить версию {fresh.Version}? Пока вы решали, вышла другая версия. Программа скачает установщик, закроется и запустится заново.{freshNotes}"))
                    {
                        vm.ShowStatus("Обновление отменено.");
                        vm.SetUpdateProgress(null);
                        installing = false;
                        return;
                    }
                }
                var host = Uri.TryCreate(fresh.DownloadUrl, UriKind.Absolute, out var du) ? du.Host : "локальный путь";
                var origin = host.Contains("github", StringComparison.OrdinalIgnoreCase) ? "GitHub" : host.Contains("yandex", StringComparison.OrdinalIgnoreCase) ? "Яндекс Диск" : host;
                AppLog.Write($"Обновление: найдена версия {fresh.Version}, источник {origin} ({host}), контрольная сумма {(string.IsNullOrWhiteSpace(fresh.Sha256) ? "не задана" : "задана")}");
                // основной источник (Яндекс Диск), а если не вышло, запасной (GitHub); при полном провале в сообщении причина по каждому
                long lastShown = 0;
                var (file, used) = await UpdateDownloader.DownloadFirstAsync(UpdateHttp, results, fresh.Version, Path.Combine(Path.GetTempPath(), "ShotDesk_update"),
                    default, null, (done, total) =>
                    {
                        var tick = Environment.TickCount64;
                        if (tick - Interlocked.Read(ref lastShown) < 300 && done != total) return;     // не чаще трёх раз в секунду
                        Interlocked.Exchange(ref lastShown, tick);
                        var mb = done / 1048576.0;
                        var pct = total is > 0 ? $"{done * 100 / total.Value}%" : $"{mb:0} МБ";
                        var text = total is > 0 ? $"Скачиваю обновление: {pct} ({mb:0.#} из {total.Value / 1048576.0:0.#} МБ)" : $"Скачиваю обновление: {mb:0.#} МБ";
                        _dispatcher.BeginInvoke(new Action(() => { vm.SetUpdateProgress(pct); vm.ShowStatus(text); }));
                    });
                if (!ReferenceEquals(used, fresh)) AppLog.Write($"Обновление: основной источник не сработал, скачано из запасного ({used.DownloadUrl})");
                AppLog.Write($"Обновление: скачано {file}, запускаю установщик");
                vm.ShowStatus("Устанавливаю…");
                Process.Start(new ProcessStartInfo(file, "/SILENT /SUPPRESSMSGBOXES /CLOSEAPPLICATIONS") { UseShellExecute = true });
                _exit();
            }
            catch (Exception ex)
            {
                installing = false;
                vm.SetUpdateProgress(null);
                AppLog.Write("Обновление не удалось: " + ex);
                vm.ShowStatus("Обновление не удалось: " + ex.Message.Replace("\r", "").Replace("\n", "; "));
                Dialogs.Info("Обновление не удалось", ex.Message);
            }
        }

        // Кнопка «Версия X: обновить» в окне: спрашиваем и ставим.
        vm.UpdateInstallRequested += info =>
        {
            var notes = string.IsNullOrWhiteSpace(info.Notes) ? "" : "\n\n" + info.Notes;
            if (Dialogs.Confirm($"Установить версию {info.Version}? Программа скачает установщик, закроется и запустится заново. Настройки и скриншоты сохранятся.{notes}"))
                Install(info);
        };

        // При запуске: нашли новую версию: предлагаем сразу (в трее — только уведомление, чтобы не выскакивало окно при входе в Windows).
        vm.UpdateFoundOnStart += info =>
        {
            if (settings.SkippedUpdateVersion == info.Version.ToString()) return;
            if (startedInTray)
            {
                _dispatcher.BeginInvoke(new Action(() =>
                    _balloon("Доступно обновление", $"ShotDesk {info.Version}. Откройте программу и нажмите «обновить».")),
                    DispatcherPriority.ApplicationIdle);
                return;
            }
            _dispatcher.BeginInvoke(new Action(() =>
            {
                var notes = string.IsNullOrWhiteSpace(info.Notes) ? "" : "\n\n" + info.Notes;
                if (Dialogs.Confirm($"Доступна версия {info.Version}. Обновить сейчас? Программа скачает установщик, закроется и запустится заново. Настройки и скриншоты сохранятся.{notes}"))
                    Install(info);
                else
                {
                    settings.SkippedUpdateVersion = info.Version.ToString();   // повторно не спрашиваем; кнопка в окне остаётся
                    try { settings.Save(settingsPath); } catch (Exception ex) { AppLog.Write("Не удалось сохранить настройки: " + ex.Message); }
                }
            }), DispatcherPriority.ApplicationIdle);
        };

        if (settings.CheckUpdatesOnStart && UpdateSources.Effective(settings).Length > 0)
            _ = vm.CheckUpdatesAsync(null, silent: true);
    }
}
