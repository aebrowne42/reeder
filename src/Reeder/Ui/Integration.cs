using System.IO;
using Microsoft.Win32;

namespace Reeder.Ui;

/// <summary>Optional right-click and Start menu entries, for this user only and fully removable.</summary>
static class Integration
{
    const string Classes = @"Software\Classes";
    static string[] Keys(string root) => [root + @"\*\shell\Reeder", root + @"\Directory\shell\Reeder"];
    static string StartMenu => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Reeder.lnk");

    public static bool Installed { get { using var k = Registry.CurrentUser.OpenSubKey(Keys(Classes)[0]); return k is not null; } }

    public static void Install(string root = Classes, string? link = null)
    {
        var exe = Environment.ProcessPath!;
        foreach (var key in Keys(root))
        {
            using var k = Registry.CurrentUser.CreateSubKey(key);
            k.SetValue("", "Open with Reeder"); k.SetValue("Icon", $"\"{exe}\"");
            using var c = k.CreateSubKey("command"); c.SetValue("", $"\"{exe}\" \"%1\"");
        }
        dynamic s = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!).CreateShortcut(link ?? StartMenu);
        s.TargetPath = exe; s.Description = "Open any file and see what's inside"; s.Save();
    }

    public static void Remove(string root = Classes, string? link = null)
    {
        foreach (var key in Keys(root)) Registry.CurrentUser.DeleteSubKeyTree(key, false);
        File.Delete(link ?? StartMenu);
    }
}
