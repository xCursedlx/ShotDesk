using System.Globalization;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

public sealed class ThumbVM
{
    public ThumbVM(string path, ShotMeta meta, Settings? settings = null)
    {
        if (settings != null)
        {
            // у копий в папках брифингов и дежурств действия в пути нет, но оно есть в имени файла: берём оттуда
            var action = meta.Action ?? (meta.Kind is ShotKind.Duty or ShotKind.Briefing or ShotKind.Had ? ActionFromName(settings, path) : null);
            HueIndex = ActionPalette.HueOf(settings, action);
            if (HueIndex == ActionPalette.None)
                HueIndex = meta.Kind is ShotKind.Duty or ShotKind.Had ? ActionPalette.DutyHue : meta.Kind == ShotKind.Briefing ? ActionPalette.BriefingHue : ActionPalette.None;
            var label = action is { } a ? settings.LabelOf(a) : null;
            var place = meta.Place is { } pl ? ShortPlace(pl, settings) : null;
            // кадры дежурства и брифинга без действия (например, больница в начале смены) подписываются самим видом папки
            // в папке дежурства или брифинга кадр без действия подписывается самой папкой (в том числе перенесённый из «На проверку»)
            if (label == null && meta.Kind is ShotKind.Duty or ShotKind.Briefing)
                label = meta.Kind == ShotKind.Duty ? settings.DutyLabel : settings.BriefingLabel;
            // кадр события HAD подписан шагом: «Рация · Вызов»
            if (label == null && meta.Kind == ShotKind.Had)
                label = ShotMetaReader.ParseName(System.IO.Path.GetFileName(path), settings).Label is { } fl ? HadNaming.Caption(fl, settings) : null;
            Caption = label != null ? (place != null ? label + " · " + place : label) : (IsReviewKind(meta) ? "На проверку" + (place != null ? " · " + place : "") : "");
            Title = label ?? (IsReviewKind(meta) ? "На проверку" : "");
            // группа «по действию»: само действие (и у копий в брифинге или дежурстве — по имени файла), а у кадров без действия —
            // вид кадра без шага: «Прогулы», «Рация», «Дежурство»; кадры «На проверку» и неподписанные — «Без действия»
            GroupAction = action;
            ActionGroup = action is { } ga ? settings.LabelOf(ga) : label is { Length: > 0 } l ? l.Split(" · ")[0] : "";
            PlaceText = meta.Place is { } fp ? settings.PlaceNames[fp] : "";
        }
        Path = path;
        Meta = meta;
        SortTime = meta.Time ?? File.GetLastWriteTime(path);
        IsReview = meta.Kind is ShotKind.Review or ShotKind.Incoming;
    }

    /// <summary>
    /// Кадр с действием во время брифинга или дежурства лежит в двух местах: в папке действия и копией в папке брифинга (дежурства).
    /// В общем списке (неделя, корень) один и тот же кадр дважды не показываем: копия скрывается, если рядом есть оригинал из папки действия.
    /// В самой папке брифинга или дежурства оригиналов нет, поэтому копии остаются.
    /// </summary>
    /// <summary>Короткое имя места для подписи под миниатюрой (полное имя узкая карточка обрезает): «Сэнди-Шорс» → «Сэнди», «Палето-Бэй» → «Палето».</summary>
    public static string ShortPlace(Place p, Settings s)
    {
        var name = s.PlaceNames[p];
        var dash = name.IndexOf('-');
        return dash > 2 ? name[..dash] : name;
    }

    public static List<ThumbVM> CollapseCopies(IEnumerable<ThumbVM> items)
    {
        var all = items.ToList();
        var originals = new HashSet<(string Key, Place? Place)>();
        foreach (var t in all)
            if (t.Meta.Kind == ShotKind.Action && MoveService.KeyOf(System.IO.Path.GetFileName(t.Path)) is { } k) originals.Add((k, t.Meta.Place));
        return all.Where(t => !(t.Meta.Kind is ShotKind.Duty or ShotKind.Briefing or ShotKind.Had
                                && MoveService.KeyOf(System.IO.Path.GetFileName(t.Path)) is { } k && originals.Contains((k, t.Meta.Place)))).ToList();
    }

    static ActionKind? ActionFromName(Settings s, string path)
    {
        var label = ShotMetaReader.ParseName(System.IO.Path.GetFileName(path), s).Label;
        return label == null ? null : s.Actions.Where(a => a.Label == label).Select(a => (ActionKind?)a.Kind).FirstOrDefault();
    }

    static bool IsReviewKind(ShotMeta m) => m.Kind is ShotKind.Review or ShotKind.Incoming;
    /// <summary>Номер оттенка действия (−1: нет цвета).</summary>
    public int HueIndex { get; } = -1;
    /// <summary>Подпись под миниатюрой: действие и место.</summary>
    public string Caption { get; } = "";
    public bool HasCaption => Caption.Length > 0;
    public override string ToString() => HasCaption ? Caption + ", " + FileName : FileName;
    public string Path { get; }
    public ShotMeta Meta { get; }
    public DateTime SortTime { get; }
    public bool IsReview { get; }
    public string FileName => System.IO.Path.GetFileName(Path);
    public string TimeText => SortTime.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);
    public string Badge => IsReview ? "!" : "✓";

    // ── подписи плитки нового стиля: время на самом кадре, действие и место строками под ним ──
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    /// <summary>Действие без места («Рация · Вызов», «На проверку»); пусто, если кадр не подписан.</summary>
    public string Title { get; } = "";
    /// <summary>Полное имя места («Сэнди-Шорс»); пусто, если место не определено.</summary>
    public string PlaceText { get; } = "";
    /// <summary>Время кадра поверх картинки: «18:56».</summary>
    public string ClockText => SortTime.ToString("HH:mm", CultureInfo.InvariantCulture);
    /// <summary>День кадра: «пт 05.12».</summary>
    public string DayText => SortTime.ToString("ddd dd.MM", Ru);
    /// <summary>Первая строка плитки: действие, а у неподписанного кадра — день.</summary>
    public string Line1 => Title.Length > 0 ? Title : DayText;
    /// <summary>Действие кадра для заголовка группы при сортировке «По действию» (по тому же полю, что и сама сортировка).</summary>
    public string ActionGroup { get; } = "";
    /// <summary>Действие для порядка «По действию»: из пути, а у копий в брифинге или дежурстве — из имени файла.</summary>
    public ActionKind? GroupAction { get; }

    /// <summary>Подпись заголовка группы в сетке нового стиля: день, действие или место — как отсортирован список.</summary>
    public string GroupLabel(string mode) => mode switch
    {
        ThumbGroups.Day => DayText.ToUpper(Ru),
        ThumbGroups.Action => ActionGroup.Length > 0 ? ActionGroup : "Без действия",
        ThumbGroups.Place => PlaceText.Length > 0 ? PlaceText : "Место не определено",
        _ => "",
    };

    /// <summary>Вторая строка плитки: место и день («Город · пт 05.12»).</summary>
    public string Line2 => string.Join(" · ", new[] { PlaceText, Title.Length > 0 ? DayText : "" }.Where(x => x.Length > 0));
}

/// <summary>Как сетка кадров делится на группы с заголовками; пусто — без заголовков.</summary>
public static class ThumbGroups
{
    public const string None = "";
    public const string Day = "day";
    public const string Action = "action";
    public const string Place = "place";

    /// <summary>Группы следуют порядку списка (в обоих стилях): новые сверху — по дням, по действию — по действию, по месту — по месту.</summary>
    public static string For(ThumbSort sort) => sort switch
    {
        ThumbSort.Action or ThumbSort.ActionRecent => Action,
        ThumbSort.Place => Place,
        _ => Day,
    };

}
