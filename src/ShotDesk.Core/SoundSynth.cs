namespace ShotDesk.Core;

/// <summary>Готовые сигналы. Каждый отличается характером (ритм, тембр, число нот), а не только высотой.</summary>
/// <summary>Новые сигналы добавлены в конец: числа в старых файлах настроек остаются прежними.</summary>
public enum SoundId { Bell, Glass, Marimba, Harp, Drop, Pulse, Sonar, Horn, Chime, Ding, Bubble, Alert, Chirp, Coin, Tick, Zen, Knock, Fanfare, Radio }

public static class SoundCatalog
{
    public static string Title(SoundId id) => id switch
    {
        SoundId.Bell => "Колокольчик: две мягкие ноты вверх",
        SoundId.Glass => "Стекло: три звонкие ноты вниз",
        SoundId.Marimba => "Маримба: быстрая деревянная трель",
        SoundId.Harp => "Арфа: лёгкое арпеджио вверх",
        SoundId.Drop => "Капля: два тихих «кап»",
        SoundId.Pulse => "Пульс: три низких глухих удара",
        SoundId.Sonar => "Сонар: долгий «пинг» с эхом",
        SoundId.Chime => "Перезвон: три светлые ноты вверх",
        SoundId.Ding => "Дзинь: одна высокая короткая нота",
        SoundId.Bubble => "Пузырёк: «блюп» вверх",
        SoundId.Alert => "Тревога: четыре чередующихся сигнала",
        SoundId.Chirp => "Щебет: быстрая птичья трель",
        SoundId.Coin => "Монета: две яркие ноты",
        SoundId.Tick => "Щелчки: два сухих «тик-тик»",
        SoundId.Zen => "Чаша: низкий долгий звон",
        SoundId.Knock => "Стук: два деревянных удара",
        SoundId.Fanfare => "Фанфара: бодрое арпеджио вверх",
        SoundId.Radio => "Рация: три коротких пика",
        _ => "Рожок: тёплое «ту-ду» вниз",
    };
}

/// <summary>Сигналы собираются из нот с плавным затуханием, готовый WAV лежит в памяти.</summary>
public static class SoundSynth
{
    public const int Rate = 22050;

    readonly record struct Voice((double Mult, double Weight)[] Partials, double Decay, double Attack, double PitchDrop = 0, double DropRate = 30);
    readonly record struct Note(double Hz, double At, double Len, Voice Voice, double Level = 1.0);

    static readonly Voice BellV = new(new[] { (1.0, 1.0), (2.0, 0.28), (3.0, 0.10), (4.2, 0.05) }, 4.2, 0.012);
    static readonly Voice GlassV = new(new[] { (1.0, 1.0), (2.76, 0.18), (5.4, 0.06) }, 5.0, 0.006);
    static readonly Voice MarimbaV = new(new[] { (1.0, 1.0), (4.0, 0.22), (10.0, 0.05) }, 9.0, 0.004);
    static readonly Voice PluckV = new(new[] { (1.0, 1.0), (2.0, 0.5), (3.0, 0.25), (4.0, 0.1) }, 6.0, 0.003);
    static readonly Voice DropV = new(new[] { (1.0, 1.0), (2.0, 0.12) }, 7.0, 0.006, 0.35, 28);
    static readonly Voice ThudV = new(new[] { (1.0, 1.0), (2.1, 0.2) }, 13.0, 0.004, 0.6, 22);
    static readonly Voice SonarV = new(new[] { (1.0, 1.0), (2.0, 0.08) }, 3.0, 0.02);
    static readonly Voice HornV = new(new[] { (1.0, 1.0), (2.0, 0.5), (3.0, 0.3), (4.0, 0.18) }, 2.4, 0.05);

    static readonly Voice BeepV = new(new[] { (1.0, 1.0) }, 9.0, 0.004);
    static readonly Voice TickV = new(new[] { (1.0, 1.0), (2.3, 0.4) }, 40.0, 0.001);
    static readonly Voice BubbleV = new(new[] { (1.0, 1.0), (2.0, 0.1) }, 8.0, 0.006, -0.55, 18);
    static readonly Voice BowlV = new(new[] { (1.0, 1.0), (2.76, 0.35), (5.4, 0.12) }, 1.6, 0.03);

    /// <summary>Сколько секунд звучит сигнал (для анимации кнопки «послушать»).</summary>
    public static double Seconds(SoundId id) { var n = Melody(id); return n.Max(x => x.At + x.Len) + 0.05; }

    static Note[] Melody(SoundId id) => id switch
    {
        SoundId.Bell => new[] { new Note(523.25, 0.00, 0.9, BellV), new Note(659.25, 0.22, 1.0, BellV) },
        SoundId.Glass => new[] { new Note(1318.5, 0.00, 0.7, GlassV), new Note(1046.5, 0.20, 0.7, GlassV), new Note(783.99, 0.40, 0.9, GlassV) },
        SoundId.Marimba => new[] { new Note(523.25, 0.00, 0.5, MarimbaV), new Note(659.25, 0.11, 0.5, MarimbaV), new Note(783.99, 0.22, 0.5, MarimbaV), new Note(1046.5, 0.33, 0.6, MarimbaV) },
        SoundId.Harp => new[] { new Note(523.25, 0.00, 0.8, PluckV), new Note(659.25, 0.10, 0.8, PluckV), new Note(783.99, 0.20, 0.8, PluckV), new Note(1046.5, 0.30, 1.0, PluckV) },
        SoundId.Drop => new[] { new Note(740.0, 0.00, 0.5, DropV), new Note(587.33, 0.38, 0.5, DropV, 0.7) },
        SoundId.Pulse => new[] { new Note(110.0, 0.00, 0.35, ThudV), new Note(110.0, 0.26, 0.35, ThudV), new Note(110.0, 0.52, 0.5, ThudV) },
        SoundId.Sonar => new[] { new Note(880.0, 0.00, 1.3, SonarV), new Note(880.0, 0.50, 1.3, SonarV, 0.35), new Note(880.0, 1.00, 1.3, SonarV, 0.15) },
        SoundId.Chime => new[] { new Note(783.99, 0.00, 0.8, BellV), new Note(987.77, 0.13, 0.8, BellV), new Note(1174.7, 0.26, 1.1, BellV) },
        SoundId.Ding => new[] { new Note(1567.98, 0.00, 0.7, BellV) },
        SoundId.Bubble => new[] { new Note(520.0, 0.00, 0.35, BubbleV), new Note(700.0, 0.20, 0.35, BubbleV, 0.8) },
        SoundId.Alert => new[] { new Note(880.0, 0.00, 0.22, HornV), new Note(660.0, 0.25, 0.22, HornV), new Note(880.0, 0.50, 0.22, HornV), new Note(660.0, 0.75, 0.30, HornV) },
        SoundId.Chirp => new[] { new Note(1567.98, 0.00, 0.25, MarimbaV), new Note(1975.5, 0.09, 0.25, MarimbaV), new Note(1567.98, 0.18, 0.25, MarimbaV), new Note(2093.0, 0.27, 0.35, MarimbaV) },
        SoundId.Coin => new[] { new Note(987.77, 0.00, 0.25, GlassV), new Note(1318.5, 0.09, 0.9, GlassV) },
        SoundId.Tick => new[] { new Note(1800.0, 0.00, 0.08, TickV), new Note(1800.0, 0.18, 0.08, TickV) },
        SoundId.Zen => new[] { new Note(220.0, 0.00, 2.2, BowlV) },
        SoundId.Knock => new[] { new Note(196.0, 0.00, 0.25, ThudV), new Note(196.0, 0.20, 0.30, ThudV, 0.8) },
        SoundId.Fanfare => new[] { new Note(392.0, 0.00, 0.5, HornV), new Note(523.25, 0.14, 0.5, HornV), new Note(659.25, 0.28, 0.5, HornV), new Note(783.99, 0.42, 0.9, HornV) },
        SoundId.Radio => new[] { new Note(1000.0, 0.00, 0.12, BeepV), new Note(1000.0, 0.20, 0.12, BeepV), new Note(1000.0, 0.40, 0.16, BeepV) },
        _ => new[] { new Note(293.66, 0.00, 0.8, HornV), new Note(220.0, 0.45, 1.2, HornV) },
    };

    public static byte[] Build(SoundId id, int volumePercent)
    {
        var notes = Melody(id);
        double total = notes.Max(n => n.At + n.Len) + 0.05;
        var buf = new double[(int)(total * Rate)];
        foreach (var n in notes) Render(buf, n);

        // нормировка: самый громкий отсчёт соответствует громкости (с запасом, чтобы не было искажений)
        double peak = Math.Max(1e-9, buf.Max(Math.Abs));
        double gain = 0.7 * Math.Clamp(volumePercent, 0, 100) / 100.0 * short.MaxValue / peak;

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataLen = buf.Length * 2;
        w.Write("RIFF"u8.ToArray()); w.Write(36 + dataLen); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(dataLen);
        foreach (var s in buf) w.Write((short)Math.Round(s * gain));
        w.Flush();
        return ms.ToArray();
    }

    static void Render(double[] buf, Note n)
    {
        int start = (int)(n.At * Rate);
        int count = Math.Min((int)(n.Len * Rate), buf.Length - start);
        var v = n.Voice;
        double phase = 0;
        for (int i = 0; i < count; i++)
        {
            double t = i / (double)Rate;
            double env = Math.Exp(-v.Decay * t) * Math.Min(1.0, t / v.Attack);
            double release = Math.Min(1.0, (count - 1 - i) / (0.03 * Rate));   // без щелчка в конце
            double hz = n.Hz * (1.0 + v.PitchDrop * Math.Exp(-v.DropRate * t));
            phase += 2 * Math.PI * hz / Rate;
            double s = 0;
            foreach (var (m, w) in v.Partials) s += w * Math.Sin(phase * m);
            buf[start + i] += s * env * release * n.Level;
        }
    }
}

/// <summary>События, для которых можно выбрать сигнал.</summary>
/// <summary>BriefingSoon добавлен в конец: порядок в старых файлах настроек не меняется.</summary>
public enum SoundEvent { Duty, Camera, Soon, Missed, Summary, CameraOn, Saved, Review, BriefingSoon, Info, HadStep, HadCooldown, HadPause, HadRepeat, HadBriefing, HadAbsence }

public static class SoundEvents
{
    public static Dictionary<SoundEvent, SoundId?> Defaults() => new()
    {
        [SoundEvent.Duty] = SoundId.Bell,
        [SoundEvent.Camera] = SoundId.Pulse,
        [SoundEvent.Soon] = SoundId.Harp,
        [SoundEvent.Missed] = SoundId.Horn,
        [SoundEvent.Summary] = SoundId.Marimba,
        [SoundEvent.CameraOn] = SoundId.Drop,
        [SoundEvent.Saved] = null,
        [SoundEvent.Review] = null,
        [SoundEvent.BriefingSoon] = SoundId.Harp,
        [SoundEvent.Info] = null,
        [SoundEvent.HadStep] = null,
        [SoundEvent.HadCooldown] = null,
        [SoundEvent.HadPause] = null,
        [SoundEvent.HadRepeat] = null,
        [SoundEvent.HadBriefing] = null,
        [SoundEvent.HadAbsence] = null,
    };

    public static Dictionary<SoundEvent, bool> DefaultCards() =>
        Enum.GetValues<SoundEvent>().ToDictionary(e => e, _ => true);

    public static string Title(SoundEvent e) => e switch
    {
        SoundEvent.Duty => "Время слота дежурства",
        SoundEvent.Camera => "Бодикамера выключена",
        SoundEvent.Soon => "Дежурство скоро начнётся",
        SoundEvent.BriefingSoon => "Брифинг скоро начнётся",
        SoundEvent.Missed => "Слот дежурства пропущен",
        SoundEvent.Summary => "Итог дежурства",
        SoundEvent.CameraOn => "Бодикамера снова включена",
        SoundEvent.Saved => "Скриншот сохранён",
        SoundEvent.Info => "Прочие подсказки и сообщения программы",
        SoundEvent.HadStep => "HAD: смена шага клавишей",
        SoundEvent.HadCooldown => "HAD: откат между проверками закончился",
        SoundEvent.HadPause => "HAD: пауза в рации закончилась",
        SoundEvent.HadRepeat => "HAD: повторный вызов / взыскание",
        SoundEvent.HadBriefing => "HAD: скоро брифинг (подготовка)",
        SoundEvent.HadAbsence => "HAD: скоро проверка на прогулы",
        _ => "Скриншот отправлен на проверку",
    };

    public static SoundEvent For(ReminderKind kind) => kind switch
    {
        ReminderKind.Duty => SoundEvent.Duty,
        ReminderKind.Camera => SoundEvent.Camera,
        ReminderKind.Soon => SoundEvent.Soon,
        ReminderKind.BriefingSoon => SoundEvent.BriefingSoon,
        ReminderKind.Missed => SoundEvent.Missed,
        ReminderKind.Summary => SoundEvent.Summary,
        ReminderKind.CameraOn => SoundEvent.CameraOn,
        ReminderKind.Saved => SoundEvent.Saved,
        ReminderKind.Info => SoundEvent.Info,
        ReminderKind.HadStep => SoundEvent.HadStep,
        ReminderKind.HadCooldown => SoundEvent.HadCooldown,
        ReminderKind.HadPause => SoundEvent.HadPause,
        ReminderKind.HadRepeat => SoundEvent.HadRepeat,
        ReminderKind.HadBriefing => SoundEvent.HadBriefing,
        ReminderKind.HadAbsence => SoundEvent.HadAbsence,
        ReminderKind.PsedCheck => SoundEvent.BriefingSoon,
        _ => SoundEvent.Review,
    };
}
