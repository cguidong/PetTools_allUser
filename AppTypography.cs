using System;
using System.IO;
using Microsoft.UI.Xaml.Media;

namespace OffWorkWidget.WinUI;

static class AppTypography
{
    public static readonly FontFamily Ui = ResolveUiFont();
    public static readonly FontFamily Numeric = Ui;

    static FontFamily ResolveUiFont()
    {
        string fontsDir = Path.Combine(AppContext.BaseDirectory, "assets", "fonts");
        if (Directory.Exists(fontsDir))
        {
            if (File.Exists(Path.Combine(fontsDir, "MiSans-VF.ttf")))
                return new FontFamily("ms-appx:///assets/fonts/MiSans-VF.ttf#MiSans VF, Segoe UI Variable Display, Microsoft YaHei UI");
            if (File.Exists(Path.Combine(fontsDir, "MiSansVF.ttf")))
                return new FontFamily("ms-appx:///assets/fonts/MiSansVF.ttf#MiSans VF, Segoe UI Variable Display, Microsoft YaHei UI");
            if (Directory.GetFiles(fontsDir, "MiSans*.ttf").Length > 0 || Directory.GetFiles(fontsDir, "MiSans*.otf").Length > 0)
                return new FontFamily("ms-appx:///assets/fonts/#MiSans, Segoe UI Variable Display, Microsoft YaHei UI");
        }

        // Fallback chain: system-installed MiSans -> Segoe UI Variable Display -> Microsoft YaHei UI.
        return new FontFamily("MiSans VF, MiSans, Segoe UI Variable Display, Microsoft YaHei UI");
    }
}
