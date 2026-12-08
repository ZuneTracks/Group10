using Windows.ApplicationModel.Activation;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Group10
{
    sealed partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            Diagnostics.Initialize(this);
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            var rootFrame = Window.Current.Content as Frame;
            if (rootFrame == null)
            {
                rootFrame = new Frame();
                rootFrame.Navigated += RootFrame_Navigated;
                Window.Current.Content = rootFrame;
                SystemNavigationManager.GetForCurrentView().BackRequested += App_BackRequested;
            }

            if (rootFrame.Content == null)
            {
                rootFrame.Navigate(typeof(MainPage), e.Arguments);
            }

            ThemeService.Apply();
            ThemeService.ApplyTitleBar();
            Window.Current.Activate();
        }

        private static void RootFrame_Navigated(object sender, Windows.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            var frame = (Frame)sender;
            SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility = frame.CanGoBack
                ? AppViewBackButtonVisibility.Visible
                : AppViewBackButtonVisibility.Collapsed;
        }

        private static void App_BackRequested(object sender, BackRequestedEventArgs e)
        {
            var frame = Window.Current.Content as Frame;
            if (e.Handled || frame == null || !frame.CanGoBack) return;
            e.Handled = true;
            frame.GoBack();
        }
    }
}
