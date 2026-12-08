using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Файлы входа в облако (scripts, вне git) попадают рядом с программой и в сборке для разработки.</summary>
public class CloudFilesTests
{
    [Fact]
    public void App_project_copies_cloud_client_files_when_present()
    {
        var proj = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "ShotDesk.App.csproj"));
        foreach (var f in new[] { "cloud-client.txt", "cloud-google.txt" })
        {
            Assert.Contains("Link=\"" + f + "\" CopyToOutputDirectory=\"PreserveNewest\"", proj);
            Assert.Contains("Condition=\"Exists('..\\..\\scripts\\" + f + "')\"", proj);   // нет файла — сборка не падает
        }
    }
}
