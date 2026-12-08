using Windows.Foundation.Metadata;
using Windows.Storage;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Group10
{
    public enum AppThemeChoice
    {
        System,
        Light,
        Dark
    }

    // Applies the user's light/dark choice to the root frame so every page and control
    // resolves ThemeResource brushes from the same theme.
    public static class ThemeService
    {
        private const string SettingKey = "AppTheme";
        private static readonly Color BrandBlue = Color.FromArgb(255, 0x14, 0x79, 0xB8);
        private static readonly Color BrandDarkBlue = Color.FromArgb(255, 0x0B, 0x5C, 0x8E);

        public static AppThemeChoice Current
        {
            get
            {
                var value = ApplicationData.Current.LocalSettings.Values[SettingKey] as string;
                AppThemeChoice choice;
                return System.Enum.TryParse(value, out choice) ? choice : AppThemeChoice.System;
            }
        }

        public static void Save(AppThemeChoice choice)
        {
            ApplicationData.Current.LocalSettings.Values[SettingKey] = choice.ToString();
            Apply();
        }

        public static void Apply()
        {
            var frame = Window.Current.Content as Frame;
            if (frame != null)
            {
                switch (Current)
                {
                    case AppThemeChoice.Light: frame.RequestedTheme = ElementTheme.Light; break;
                    case AppThemeChoice.Dark: frame.RequestedTheme = ElementTheme.Dark; break;
                    default: frame.RequestedTheme = ElementTheme.Default; break;
                }
            }
            ApplyStatusBar();
        }

        // Paints the phone status bar in the brand blue so its white icons stay readable in either theme.
        private static void ApplyStatusBar()
        {
            if (!ApiInformation.IsTypePresent("Windows.UI.ViewManagement.StatusBar")) return;
            var statusBar = StatusBar.GetForCurrentView();
            statusBar.BackgroundColor = BrandDarkBlue;
            statusBar.BackgroundOpacity = 1;
            statusBar.ForegroundColor = Colors.White;
        }

        public static void ApplyTitleBar()
        {
            var titleBar = ApplicationView.GetForCurrentView().TitleBar;
            if (titleBar == null) return;
            titleBar.BackgroundColor = BrandDarkBlue;
            titleBar.ForegroundColor = Colors.White;
            titleBar.ButtonBackgroundColor = BrandDarkBlue;
            titleBar.ButtonForegroundColor = Colors.White;
            titleBar.InactiveBackgroundColor = BrandBlue;
            titleBar.ButtonInactiveBackgroundColor = BrandBlue;
        }
    }
}
