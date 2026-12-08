namespace ShotDesk.Core;

/// <summary>Распознавание отделено от правил: Windows OCR, Tesseract или тестовая заглушка.</summary>
public interface IRecognizer
{
    Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default);
}

/// <summary>Чтение чата игры (зона Settings.ChatZone). Нужно только для проверки рации, поэтому отдельный интерфейс: обычные снимки чат не читают.</summary>
public interface IChatReader
{
    Task<IReadOnlyList<TextLine>> ReadChatAsync(byte[] png, CancellationToken ct = default);
}
