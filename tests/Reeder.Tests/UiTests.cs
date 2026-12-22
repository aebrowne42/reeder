using Microsoft.Win32;
using Reeder.Ui;

namespace Reeder.Tests;

public class UiTests
{
    [Fact]
    public void Font_preview_uses_the_file_itself()
    {
        foreach (var (file, name) in new[] { ("georgia.ttf", "Georgia"), ("consola.ttf", "Consolas") })
        {
            var f = Views.LoadFont(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file));
            Assert.Contains(name, f.FamilyNames.Values);
        }
    }

    [Fact]
    public void Right_click_entries_are_added_and_fully_removed()
    {
        // A scratch key and folder, so the real menus aren't touched.
        var root = @"Software\ReederTest-" + Guid.NewGuid().ToString("N"); var link = T.PathFor("Reeder.lnk");
        try
        {
            Integration.Install(root, link);
            using (var k = Registry.CurrentUser.OpenSubKey(root + @"\*\shell\Reeder\command")) Assert.Equal($"\"{Environment.ProcessPath}\" \"%1\"", k!.GetValue(""));
            Assert.Equal(Environment.ProcessPath, T.Open(link).Rows()[0][1] as string, ignoreCase: true);
            Integration.Remove(root, link);
            Assert.Null(Registry.CurrentUser.OpenSubKey(root + @"\*\shell\Reeder")); Assert.False(File.Exists(link));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
    }
}
