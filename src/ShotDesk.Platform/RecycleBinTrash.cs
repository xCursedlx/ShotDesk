using Microsoft.VisualBasic.FileIO;
using ShotDesk.Core;

namespace ShotDesk.Platform;

/// <summary>Удаление файла в корзину Windows (не навсегда).</summary>
public sealed class RecycleBinTrash : ITrash
{
    /// <summary>У локальных дисков корзина есть; у сетевых и съёмных файл удалился бы навсегда без вопроса.</summary>
    public static bool HasRecycleBin(DriveType type) => type == DriveType.Fixed;

    public void Delete(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(root))
        {
            DriveType type;
            try { type = new DriveInfo(root).DriveType; } catch { type = DriveType.Fixed; }
            if (!HasRecycleBin(type))
                throw new IOException($"На диске {root} нет корзины: файл не удалён, чтобы не потерять его навсегда. Удалите его вручную.");
        }
        if (Directory.Exists(path))
            FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);   // папка целиком, вместе с содержимым
        else
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }
}
