using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace VpmLinux;

public class Settings
{
    public string Root { get; set; } = "";
    public string Destination { get; set; } = "";
    public int LutrisId { get; set; }
    public static string FileName => Path.Combine(Local.DirectoryFor("XDG_CONFIG_HOME", ".config"), "settings.json");
    public void Save() => Local.Save(FileName, this);
}

public class App : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme { DensityStyle = DensityStyle.Compact });
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var config = Local.Read<Settings>(Settings.FileName);
            if (desktop.Args is [var path]) config = new Settings { Root = path };
            desktop.MainWindow = new MainWindow(config);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
