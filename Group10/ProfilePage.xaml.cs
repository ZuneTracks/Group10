using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Group10
{
    public sealed partial class ProfilePage : Page
    {
        private static readonly int[] SmsDurations = { 1, 2, 4, 8, 12, 24, 48 };
        private readonly ObservableCollection<KnownUser> blocked = new ObservableCollection<KnownUser>();
        private bool loading;

        public ProfilePage()
        {
            InitializeComponent();
            BlockedList.ItemsSource = blocked;
            foreach (var hours in SmsDurations) SmsDurationBox.Items.Add(hours == 1 ? "1 hour" : hours + " hours");
            SmsDurationBox.SelectedIndex = SmsDurations.Length - 1;
            switch (ThemeService.Current)
            {
                case AppThemeChoice.Light: ThemeLightOption.IsChecked = true; break;
                case AppThemeChoice.Dark: ThemeDarkOption.IsChecked = true; break;
                default: ThemeSystemOption.IsChecked = true; break;
            }
            BackgroundCheckToggle.IsOn = BackgroundSync.IsEnabled;
            var version = Package.Current.Id.Version;
            AboutBuildText.Text = string.Format("Build {0}.{1}.{2}.{3}", version.Major, version.Minor, version.Build, version.Revision);
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (AppSession.Api == null) return;
            ShowUser(AppSession.CurrentUser);
            await LoadAsync();
        }

        private async Task LoadAsync()
        {
            try
            {
                var user = await AppSession.Api.GetCurrentUserAsync();
                AppSession.CurrentUser = user;
                ShowUser(user);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Profile could not be loaded.", exception);
                StatusText.Text = "Profile could not be loaded.";
            }

            try
            {
                blocked.Clear();
                foreach (var userId in await AppSession.Api.GetBlockedUserIdsAsync()) blocked.Add(AppSession.Lookup(userId));
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Blocked users could not be loaded.", exception);
            }
            NoBlocksText.Visibility = blocked.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowUser(GroupMeUser user)
        {
            if (user == null) return;
            loading = true;
            DisplayNameText.Text = user.Name ?? string.Empty;
            PhoneText.Text = user.PhoneNumber ?? string.Empty;
            InitialsText.Text = user.Initials;
            AvatarBrush.ImageSource = user.Avatar;
            NameBox.Text = user.Name ?? string.Empty;
            EmailBox.Text = user.Email ?? string.Empty;
            SmsToggle.IsOn = user.SmsMode;
            loading = false;
        }

        private async void SaveProfileButton_Click(object sender, RoutedEventArgs e)
        {
            var name = NameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                StatusText.Text = "Enter a name.";
                return;
            }

            SaveProfileButton.IsEnabled = false;
            try
            {
                var zip = ZipBox.Text.Trim();
                var user = await AppSession.Api.UpdateCurrentUserAsync(name, EmailBox.Text.Trim(), string.IsNullOrWhiteSpace(zip) ? null : zip, null);
                AppSession.CurrentUser = user;
                ShowUser(user);
                StatusText.Text = "Profile saved.";
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Profile could not be saved.", exception);
                StatusText.Text = "Profile could not be saved. " + (exception is GroupMeApiException ? exception.Message : string.Empty);
            }
            finally
            {
                SaveProfileButton.IsEnabled = true;
            }
        }

        private async void ChangePhotoButton_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary, ViewMode = PickerViewMode.Thumbnail };
            foreach (var extension in new[] { ".jpg", ".jpeg", ".png" }) picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            ChangePhotoButton.IsEnabled = false;
            StatusText.Text = "Uploading photo...";
            try
            {
                var url = await AppSession.Api.UploadImageAsync(await ReadBytesAsync(file), file.ContentType);
                var user = await AppSession.Api.UpdateCurrentUserAsync(null, null, null, url);
                AppSession.CurrentUser = user;
                ShowUser(user);
                StatusText.Text = "Profile photo updated.";
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Profile photo could not be updated.", exception);
                StatusText.Text = "Profile photo could not be updated.";
            }
            finally
            {
                ChangePhotoButton.IsEnabled = true;
            }
        }

        private async void SmsToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (loading || AppSession.Api == null) return;
            var enable = SmsToggle.IsOn;
            try
            {
                if (enable)
                {
                    var hours = SmsDurations[Math.Max(0, SmsDurationBox.SelectedIndex)];
                    await AppSession.Api.EnableSmsModeAsync(hours);
                    StatusText.Text = "SMS mode is on for " + (hours == 1 ? "1 hour." : hours + " hours.");
                }
                else
                {
                    await AppSession.Api.DisableSmsModeAsync();
                    StatusText.Text = "SMS mode is off.";
                }
            }
            catch (Exception exception)
            {
                Diagnostics.Error("SMS mode could not be changed.", exception);
                StatusText.Text = "SMS mode could not be changed.";
                loading = true;
                SmsToggle.IsOn = !enable;
                loading = false;
            }
        }

        private async void UnblockButton_Click(object sender, RoutedEventArgs e)
        {
            var user = (sender as FrameworkElement)?.Tag as KnownUser;
            if (user == null) return;
            try
            {
                await AppSession.Api.UnblockUserAsync(user.UserId);
                blocked.Remove(user);
                NoBlocksText.Visibility = blocked.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                StatusText.Text = user.Name + " was unblocked.";
            }
            catch (Exception exception)
            {
                Diagnostics.Error("User could not be unblocked.", exception);
                StatusText.Text = "User could not be unblocked.";
            }
        }

        private async void BackgroundCheckToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (BackgroundCheckToggle.IsOn == BackgroundSync.IsEnabled) return;
            BackgroundSync.IsEnabled = BackgroundCheckToggle.IsOn;
            await BackgroundSync.UpdateRegistrationAsync();
        }

        private void ThemeOption_Checked(object sender, RoutedEventArgs e)
        {
            AppThemeChoice choice;
            var tag = (sender as FrameworkElement)?.Tag as string;
            if (Enum.TryParse(tag, out choice) && choice != ThemeService.Current) ThemeService.Save(choice);
        }

        private void DiagnosticsButton_Click(object sender, RoutedEventArgs e)
        {
            AppSession.PendingAction = PendingMainAction.ShowDiagnostics;
            GoBack();
        }

        private void SignOutButton_Click(object sender, RoutedEventArgs e)
        {
            AppSession.PendingAction = PendingMainAction.SignOut;
            GoBack();
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            GoBack();
        }

        private void GoBack()
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }

        internal static async Task<byte[]> ReadBytesAsync(StorageFile file)
        {
            var buffer = await FileIO.ReadBufferAsync(file);
            var bytes = new byte[buffer.Length];
            using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(bytes);
            return bytes;
        }
    }
}
