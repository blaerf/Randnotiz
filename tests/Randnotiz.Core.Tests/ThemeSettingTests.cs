using Randnotiz.Core;
using Xunit;

namespace Randnotiz.Core.Tests;

/// <summary>Design-Einstellung (ab 0.21.0) in werkzeuge.json.</summary>
public class ThemeSettingTests
{
    [Fact]
    public void Theme_follows_windows_at_first_and_is_remembered()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(dir, "werkzeuge.json");
            Assert.Equal(AppTheme.System, new ToolSettings(path).Theme);
            // Datei von 0.20.0 ohne Eintrag: wie Windows, alles andere bleibt
            File.WriteAllText(path, """{"schema":1,"current":"Pencil","tools":{},"shapes":false,"wheel":true}""");
            var tools = new ToolSettings(path);
            Assert.Equal(AppTheme.System, tools.Theme);
            tools.SetTheme(AppTheme.Dark);
            var reread = new ToolSettings(path);
            Assert.Equal(AppTheme.Dark, reread.Theme);
            Assert.True(reread.UseWheel);
            Assert.False(reread.Shapes);
            Assert.Equal(InkKind.Pencil, reread.Current);
            reread.SetTheme(AppTheme.Light);
            Assert.Equal(AppTheme.Light, new ToolSettings(path).Theme);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Unknown_theme_value_falls_back_to_windows()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(dir, "werkzeuge.json");
            File.WriteAllText(path, """{"schema":1,"current":"Pen","tools":{},"theme":7}""");
            Assert.Equal(AppTheme.System, new ToolSettings(path).Theme);
        }
        finally { Directory.Delete(dir, true); }
    }
}
