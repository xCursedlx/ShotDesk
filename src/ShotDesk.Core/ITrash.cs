namespace ShotDesk.Core;

/// <summary>Удаление в корзину Windows (реализация в ShotDesk.Platform).</summary>
public interface ITrash
{
    void Delete(string path);
}
