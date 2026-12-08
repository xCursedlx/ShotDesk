namespace ShotDesk.Core;

/// <summary>Вид действия: идентификатор записи из Settings.Actions. Три встроенных — для удобства и тестов.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(ActionKindConverter))]
public readonly record struct ActionKind(string Id)
{
    public static readonly ActionKind Pill = new("Pill");
    public static readonly ActionKind Vaccine = new("Vaccine");
    public static readonly ActionKind Pmp = new("Pmp");
    public static readonly ActionKind Cert = new("Cert");
    /// <summary>Гос. волна о выдаче справок (PSED): один кадр с плашкой «Ваше объявление было одобрено».</summary>
    public static readonly ActionKind GovWave = new("GovWave");
    public override string ToString() => Id;
}

public sealed class ActionKindConverter : System.Text.Json.Serialization.JsonConverter<ActionKind>
{
    public override ActionKind Read(ref System.Text.Json.Utf8JsonReader r, Type t, System.Text.Json.JsonSerializerOptions o)
        => new(r.GetString() ?? "");
    public override void Write(System.Text.Json.Utf8JsonWriter w, ActionKind v, System.Text.Json.JsonSerializerOptions o)
        => w.WriteStringValue(v.Id);
}
public enum Place { City, SandyShores, Paleto }
public enum CameraState { Unknown, On, Off }
public enum Shift { Day, Night }

/// <summary>Результат монитора бодикамеры (этап 5). Приёмку скриншота он не меняет.</summary>
public sealed record CameraStatus(CameraState State, DateTime CheckedAtMsk);

/// <summary>Строка текста, найденная распознаванием; Y — положение по вертикали внутри зоны.</summary>
public sealed record TextLine(string Text, double Y);

/// <summary>
/// Что найдено на кадре. Plates — тексты плашек сверху вниз.
/// BodycamCounterSec — счётчик «чч:мм:сс с начала записи» (нужен монитору камеры, не приёмке).
/// </summary>
public sealed record FrameAnalysis(
    IReadOnlyList<string> Plates,
    bool HasBodycam,
    bool HasPhoneWithTime,
    int? BodycamCounterSec = null,
    DateTime? BodycamRecFrom = null,
    bool? BodycamRecording = null);

/// <summary>Папка брифинга или дежурства: неделя, в которой она создана, и её имя.</summary>
public sealed record FolderRef(string Week, string Name);

public sealed record PlacementRequest(
    FrameAnalysis Frame,
    Place Place,
    DateTime TakenAtMsk,
    int Rank,
    FolderRef? ActiveDuty = null,
    DateTime? ForcedWeekMonday = null,
    IReadOnlyList<FolderRef>? ActiveBriefings = null,
    int DutyShotCount = 0,
    HadRef? ActiveHad = null,
    IReadOnlyList<FolderRef>? PreBriefings = null,
    bool BeforeBriefingStart = false);

/// <summary>Куда положить файл. Пути относительные, от корневой папки.</summary>
public sealed record PlacementResult(
    IReadOnlyList<string> Directories,
    string FileName,
    string? ReviewReason,
    string Summary)
{
    public bool IsReview => ReviewReason != null;
}

/// <summary>CameraOn: true — по снимку видно, что бодикамера пишет; false — выключена; null — по снимку не понять.</summary>
public sealed record PipelineResult(PlacementResult Plan, IReadOnlyList<string> SavedPaths, bool NothingRecognized = false, bool? CameraOn = null);

/// <summary>
/// Следит за «слепотой» распознавания: несколько кадров подряд, на которых не найдено ничего
/// (ни плашки действия, ни бодикамеры, ни телефона), говорят о сбое: сменилось разрешение, масштаб или интерфейс игры.
/// Предупреждение выдаётся один раз за серию и сбрасывается первым нормально прочитанным кадром.
/// </summary>
public sealed class RecognitionHealth
{
    public const int Threshold = 3;
    int _streak; bool _warned;
    (int W, int H)? _lastGoodSize;

    /// <summary>Учитывает очередной кадр; возвращает текст предупреждения или null.</summary>
    public string? Record(bool nothingRecognized, int width, int height)
    {
        if (!nothingRecognized)
        {
            _streak = 0; _warned = false; _lastGoodSize = (width, height);
            return null;
        }
        _streak++;
        if (_streak < Threshold || _warned) return null;
        _warned = true;
        var text = $"{_streak} кадра подряд без единой распознанной плашки. Проверьте, что игра в оконном режиме без рамки, а разрешение и масштаб интерфейса не менялись.";
        if (_lastGoodSize is { } g && (g.W != width || g.H != height))
            text += $" Размер кадра изменился: было {g.W}×{g.H}, стало {width}×{height}.";
        return text;
    }
}
