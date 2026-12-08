using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Background;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Group10
{
    sealed partial class App : Application
    {
        public static bool IsInForeground { get; private set; }

        public App()
        {
            InitializeComponent();
            Diagnostics.Initialize(this);
            LeavingBackground += (sender, args) => IsInForeground = true;
            EnteredBackground += (sender, args) => IsInForeground = false;
        }

        protected override async void OnBackgroundActivated(BackgroundActivatedEventArgs args)
        {
            base.OnBackgroundActivated(args);
            var deferral = args.TaskInstance.GetDeferral();
            try
            {
                if (args.TaskInstance.Task.Name == BackgroundSync.TaskName) await BackgroundSync.RunAsync(args.TaskInstance, IsInForeground);
            }
            finally
            {
                deferral.Complete();
            }
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.Arguments) && e.Arguments.StartsWith(BackgroundSync.LaunchPrefix, System.StringComparison.Ordinal))
            {
                AppSession.PendingConversationId = e.Arguments.Substring(BackgroundSync.LaunchPrefix.Length);
            }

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
            else if (AppSession.PendingConversationId != null)
            {
                // Toast tapped while running: return to the chat list, which opens the conversation.
                while (rootFrame.CanGoBack && !(rootFrame.Content is MainPage)) rootFrame.GoBack();
                var main = rootFrame.Content as MainPage;
                if (main != null) main.OpenPendingConversation();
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
