using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.Contacts;
using Windows.ApplicationModel.DataTransfer;
using Windows.Security.Authentication.Web;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Group10
{
    public sealed partial class MainPage : Page
    {
        private readonly TokenStore tokenStore = new TokenStore();
        private readonly ObservableCollection<ChatGroup> groups = new ObservableCollection<ChatGroup>();
        private readonly ObservableCollection<ChatMessage> messages = new ObservableCollection<ChatMessage>();
        private const double WideLayoutWidth = 720;
        private GroupMeApiClient api;
        private PushClient push;
        private string currentUserId;
        private bool initialized;
        private bool isNarrow;
        private bool showingConversation;
        private StorageFile pendingPhoto;

        public MainPage()
        {
            InitializeComponent();
            GroupsList.ItemsSource = groups;
            MessagesList.ItemsSource = messages;
            DataTransferManager.GetForCurrentView().DataRequested += DiagnosticsShare_DataRequested;
            Loaded += async (sender, args) =>
            {
                if (initialized) return;
                initialized = true;
                await RestoreSessionAsync();
                if (Diagnostics.HasPendingCrash) SetStatus("Group10 closed unexpectedly last time. Open Diagnostics to share the report.");
            };
        }

        protected override async void OnNavigatedTo(Windows.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SystemNavigationManager.GetForCurrentView().BackRequested += MainPage_BackRequested;
            var action = AppSession.PendingAction;
            var conversation = AppSession.PendingConversation;
            AppSession.PendingAction = PendingMainAction.None;
            AppSession.PendingConversation = null;
            if (api == null) return;

            ShowProfile(AppSession.CurrentUser);
            switch (action)
            {
                case PendingMainAction.SignOut:
                    SignOut();
                    return;
                case PendingMainAction.ShowDiagnostics:
                    OpenDiagnostics();
                    return;
                case PendingMainAction.RefreshConversations:
                    try
                    {
                        await LoadConversationsAsync();
                    }
                    catch (Exception exception)
                    {
                        Diagnostics.Error("Chats could not be refreshed.", exception);
                    }
                    break;
            }

            if (conversation != null) OpenConversation(conversation);
        }

        protected override void OnNavigatedFrom(Windows.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            SystemNavigationManager.GetForCurrentView().BackRequested -= MainPage_BackRequested;
        }

        private void OpenConversation(ChatGroup conversation)
        {
            var existing = conversation.IsDirect
                ? groups.FirstOrDefault(item => item.IsDirect && item.DirectUserId == conversation.DirectUserId)
                : groups.FirstOrDefault(item => !item.IsDirect && item.Id == conversation.Id);
            if (existing == null)
            {
                groups.Insert(0, conversation);
                existing = conversation;
            }
            GroupsList.SelectedItem = existing;
            ShowConversation();
        }

        private void ShowProfile(GroupMeUser user)
        {
            ProfileInitials.Text = user == null ? string.Empty : user.Initials;
            ProfileAvatar.ImageSource = user == null ? null : user.Avatar;
        }

        private void ProfileButton_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(ProfilePage));
        }

        private async Task RestoreSessionAsync()
        {
            var token = tokenStore.GetToken();
            if (!string.IsNullOrWhiteSpace(token)) await StartSessionAsync(token);
        }

        private async void SignInButton_Click(object sender, RoutedEventArgs e)
        {
            if (ClientConfiguration.GroupMeClientId == "REPLACE_WITH_GROUPME_CLIENT_ID")
            {
                SetStatus("GroupMe app registration has not been configured.");
                return;
            }

            var authorization = new Uri("https://oauth.groupme.com/oauth/authorize?client_id=" + Uri.EscapeDataString(ClientConfiguration.GroupMeClientId));
            var result = await WebAuthenticationBroker.AuthenticateAsync(WebAuthenticationOptions.None, authorization, new Uri(ClientConfiguration.RedirectUri));
            string token;
            if (result.ResponseStatus == WebAuthenticationStatus.UserCancel)
            {
                SetStatus("Sign-in was cancelled.");
                return;
            }

            if (result.ResponseStatus != WebAuthenticationStatus.Success)
            {
                SetStatus("GroupMe could not complete sign-in.");
                return;
            }

            if (!TryGetToken(result.ResponseData, out token))
            {
                SetStatus("GroupMe did not return a token. Check the registered callback URL.");
                return;
            }

            tokenStore.SaveToken(token);
            await StartSessionAsync(token);
        }

        private async Task StartSessionAsync(string token)
        {
            try
            {
                api = new GroupMeApiClient(token);
                var user = await api.GetCurrentUserAsync();
                currentUserId = user.Id;
                AppSession.Api = api;
                AppSession.CurrentUser = user;
                ShowProfile(user);
                await LoadConversationsAsync();
                AuthenticationPane.Visibility = Visibility.Collapsed;
                AppShell.Visibility = Visibility.Visible;
                UpdateLayoutMode();
                SetStatus("Signed in as " + user.Name + ".");
                push = new PushClient(token);
                push.MessageReceived += Push_MessageReceived;
                _ = push.StartAsync(user.Id);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("GroupMe could not be reached.", exception);
                SetStatus("GroupMe could not be reached.");
            }
        }

        private async Task LoadConversationsAsync()
        {
            var groupsTask = api.GetGroupsAsync();
            var chatsTask = api.GetChatsAsync();
            var loadedGroups = await groupsTask;
            IReadOnlyList<ChatGroup> loadedChats;
            try
            {
                loadedChats = await chatsTask;
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Direct message list could not be loaded.", exception);
                loadedChats = new List<ChatGroup>();
            }

            var started = groups.Where(item => item.IsDirect && !loadedChats.Any(chat => chat.DirectUserId == item.DirectUserId)).ToList();
            groups.Clear();
            foreach (var chat in loadedChats) AppSession.Remember(chat.DirectUserId, chat.Name, chat.ImageUrl);
            foreach (var conversation in loadedGroups.Concat(loadedChats).Concat(started).OrderByDescending(item => item.LastActivity))
            {
                groups.Add(conversation);
            }
            Diagnostics.Info("Loaded " + loadedGroups.Count + " groups and " + loadedChats.Count + " direct chats");
        }

        private void AppShell_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateLayoutMode();
        }

        private void UpdateLayoutMode()
        {
            isNarrow = AppShell.ActualWidth > 0 && AppShell.ActualWidth < WideLayoutWidth;
            if (isNarrow)
            {
                ListColumn.Width = new GridLength(1, GridUnitType.Star);
                ConversationColumn.Width = new GridLength(0);
                Grid.SetColumn(ConversationPanel, 0);
                ChatListPanel.Visibility = showingConversation ? Visibility.Collapsed : Visibility.Visible;
                ConversationPanel.Visibility = showingConversation ? Visibility.Visible : Visibility.Collapsed;
                ConversationBackButton.Visibility = Visibility.Visible;
            }
            else
            {
                ListColumn.Width = new GridLength(320);
                ConversationColumn.Width = new GridLength(1, GridUnitType.Star);
                Grid.SetColumn(ConversationPanel, 1);
                ChatListPanel.Visibility = Visibility.Visible;
                ConversationPanel.Visibility = Visibility.Visible;
                ConversationBackButton.Visibility = Visibility.Collapsed;
            }
        }

        private void ShowConversation()
        {
            showingConversation = true;
            UpdateLayoutMode();
        }

        private void ShowChatList()
        {
            showingConversation = false;
            UpdateLayoutMode();
        }

        private void GroupsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem == GroupsList.SelectedItem) ShowConversation();
        }

        private void ConversationBackButton_Click(object sender, RoutedEventArgs e)
        {
            ShowChatList();
        }

        private void MainPage_BackRequested(object sender, BackRequestedEventArgs e)
        {
            if (e.Handled) return;
            if (DiagnosticsPane.Visibility == Visibility.Visible) DiagnosticsPane.Visibility = Visibility.Collapsed;
            else if (DirectMessagePane.Visibility == Visibility.Visible) DirectMessagePane.Visibility = Visibility.Collapsed;
            else if (CreateGroupPane.Visibility == Visibility.Visible) CreateGroupPane.Visibility = Visibility.Collapsed;
            else if (isNarrow && showingConversation) ShowChatList();
            else return;
            e.Handled = true;
        }

        private async void GroupsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null || api == null) return;
            ConversationTitle.Text = group.Name;
            ConversationInitials.Text = group.Initials;
            ConversationAvatar.ImageSource = group.Avatar;
            AddGroupMemberButton.Visibility = group.IsDirect ? Visibility.Collapsed : Visibility.Visible;
            EmptyConversationText.Visibility = Visibility.Collapsed;
            ShowConversation();
            try
            {
                Diagnostics.Info("Opening " + (group.IsDirect ? "direct conversation " + group.DirectUserId : "group " + group.Id));
                messages.Clear();
                var loadedMessages = group.IsDirect
                    ? await api.GetDirectMessagesAsync(group.DirectUserId)
                    : await api.GetMessagesAsync(group.Id);
                foreach (var message in loadedMessages.Reverse())
                {
                    message.ApplyCurrentUser(currentUserId);
                    AppSession.Remember(message.SenderId, message.SenderName, message.AvatarUrl);
                    messages.Add(message);
                }
                Diagnostics.Info("Loaded " + loadedMessages.Count + " messages");
                SetStatus(loadedMessages.Count == 0 ? "No messages yet." : string.Empty);
                if (messages.Count > 0) MessagesList.ScrollIntoView(messages[messages.Count - 1]);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Messages could not be loaded.", exception);
                SetStatus("Messages could not be loaded.");
            }
        }

        private async void SendButton_Click(object sender, RoutedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            var text = MessageBox.Text.Trim();
            var photo = pendingPhoto;
            if (group == null || api == null || (string.IsNullOrWhiteSpace(text) && photo == null)) return;
            SendButton.IsEnabled = false;
            AttachPhotoButton.IsEnabled = false;
            try
            {
                string imageUrl = null;
                if (photo != null)
                {
                    SetStatus("Uploading photo...");
                    imageUrl = await UploadPhotoAsync(photo);
                }

                if (group.IsDirect)
                {
                    await api.SendDirectMessageAsync(group.DirectUserId, text, imageUrl);
                }
                else
                {
                    await api.SendMessageAsync(group.Id, text, imageUrl);
                }
                MessageBox.Text = string.Empty;
                ClearPendingPhoto();
                SetStatus(string.Empty);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Message could not be sent.", exception);
                SetStatus("Message could not be sent. " + (exception is GroupMeApiException ? exception.Message : string.Empty));
            }
            finally
            {
                SendButton.IsEnabled = true;
                AttachPhotoButton.IsEnabled = true;
            }
        }

        private async void AttachPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
                ViewMode = Windows.Storage.Pickers.PickerViewMode.Thumbnail
            };
            foreach (var extension in new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp" }) picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            pendingPhoto = file;
            var preview = new Windows.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 112 };
            using (var stream = await file.OpenReadAsync()) await preview.SetSourceAsync(stream);
            PendingPhotoImage.Source = preview;
            PendingPhotoText.Text = file.Name;
            PendingPhotoPanel.Visibility = Visibility.Visible;
        }

        private void RemovePendingPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            ClearPendingPhoto();
        }

        private void ClearPendingPhoto()
        {
            pendingPhoto = null;
            PendingPhotoImage.Source = null;
            PendingPhotoPanel.Visibility = Visibility.Collapsed;
        }

        private async Task<string> UploadPhotoAsync(StorageFile file)
        {
            var buffer = await FileIO.ReadBufferAsync(file);
            var bytes = new byte[buffer.Length];
            using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer)) reader.ReadBytes(bytes);
            return await api.UploadImageAsync(bytes, string.IsNullOrWhiteSpace(file.ContentType) ? "image/jpeg" : file.ContentType);
        }

        private async void LikeMessageButton_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var message = button == null ? null : button.Tag as ChatMessage;
            if (message == null || api == null || string.IsNullOrWhiteSpace(message.ConversationId)) return;

            var wasLiked = message.IsLikedByMe;
            message.IsLikedByMe = !wasLiked;
            message.LikeCount = Math.Max(0, message.LikeCount + (wasLiked ? -1 : 1));
            try
            {
                if (wasLiked) await api.UnlikeMessageAsync(message.ConversationId, message.Id);
                else await api.LikeMessageAsync(message.ConversationId, message.Id);
            }
            catch (Exception exception)
            {
                message.IsLikedByMe = wasLiked;
                message.LikeCount = Math.Max(0, message.LikeCount + (wasLiked ? 1 : -1));
                Diagnostics.Error(wasLiked ? "The like could not be removed." : "The message could not be liked.", exception);
                SetStatus(wasLiked ? "The like could not be removed." : "The message could not be liked.");
            }
        }

        private async void MessageImage_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            var message = (sender as FrameworkElement)?.Tag as ChatMessage;
            Uri uri;
            if (message != null && Uri.TryCreate(message.ImageUrl, UriKind.Absolute, out uri)) await Windows.System.Launcher.LaunchUriAsync(uri);
        }

        private async void MessageLocation_Click(object sender, RoutedEventArgs e)
        {
            var message = (sender as FrameworkElement)?.Tag as ChatMessage;
            if (message == null || !message.Latitude.HasValue || !message.Longitude.HasValue) return;
            var point = message.Latitude.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "_" + message.Longitude.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var name = Uri.EscapeDataString(string.IsNullOrWhiteSpace(message.LocationName) ? "Shared location" : message.LocationName);
            await Windows.System.Launcher.LaunchUriAsync(new Uri("bingmaps:?collection=point." + point + "_" + name + "&lvl=15"));
        }

        private async void LoadOlderMessagesButton_Click(object sender, RoutedEventArgs e)
        {
            var conversation = GroupsList.SelectedItem as ChatGroup;
            if (conversation == null || api == null || messages.Count == 0) return;

            try
            {
                var oldestMessageId = messages[0].Id;
                var olderMessages = conversation.IsDirect
                    ? await api.GetDirectMessagesAsync(conversation.DirectUserId, oldestMessageId)
                    : await api.GetMessagesAsync(conversation.Id, oldestMessageId);
                foreach (var message in olderMessages)
                {
                    message.ApplyCurrentUser(currentUserId);
                    messages.Insert(0, message);
                }
                SetStatus(olderMessages.Count == 0 ? "No older messages." : "Older messages loaded.");
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Older messages could not be loaded.", exception);
                SetStatus("Older messages could not be loaded.");
            }
        }

        private async void AddGroupMemberButton_Click(object sender, RoutedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null || group.IsDirect || api == null)
            {
                SetStatus("Select a group before inviting a contact.");
                return;
            }

            var picker = new ContactPicker();
            picker.DesiredFieldsWithContactFieldType.Add(ContactFieldType.PhoneNumber);
            var contact = await picker.PickContactAsync();
            var phone = contact == null ? null : contact.Phones.FirstOrDefault();
            if (phone == null || string.IsNullOrWhiteSpace(phone.Number))
            {
                if (contact != null) SetStatus("The selected contact has no phone number.");
                return;
            }

            try
            {
                await api.AddMemberByPhoneAsync(group.Id, contact.DisplayName, phone.Number);
                SetStatus("Invitation sent to " + contact.DisplayName + ".");
            }
            catch (Exception exception)
            {
                Diagnostics.Error("The contact could not be invited.", exception);
                SetStatus("The contact could not be invited.");
            }
        }

        private void SignOut()
        {
            if (push != null) push.Dispose();
            push = null;
            tokenStore.ClearToken();
            api = null;
            currentUserId = null;
            AppSession.Clear();
            ShowProfile(null);
            groups.Clear();
            messages.Clear();
            ConversationTitle.Text = "Select a chat";
            ConversationInitials.Text = string.Empty;
            ConversationAvatar.ImageSource = null;
            EmptyConversationText.Visibility = Visibility.Visible;
            showingConversation = false;
            AppShell.Visibility = Visibility.Collapsed;
            AuthenticationPane.Visibility = Visibility.Visible;
            SetStatus("Signed out.");
        }

        private async void Push_MessageReceived(object sender, ChatMessage message)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                var isDirect = string.IsNullOrWhiteSpace(message.GroupId);
                var otherUserId = string.Equals(message.SenderId, currentUserId, StringComparison.Ordinal)
                    ? message.RecipientId
                    : message.SenderId;
                var conversation = groups.FirstOrDefault(item => isDirect
                    ? item.IsDirect && item.DirectUserId == otherUserId
                    : !item.IsDirect && item.Id == message.GroupId);
                var selected = GroupsList.SelectedItem as ChatGroup;

                if (conversation == null && isDirect && !string.IsNullOrWhiteSpace(otherUserId))
                {
                    conversation = new ChatGroup { Id = "direct:" + otherUserId, DirectUserId = otherUserId, Name = message.SenderName };
                    groups.Insert(0, conversation);
                }

                if (conversation != null)
                {
                    conversation.Preview = (isDirect ? string.Empty : message.SenderName + ": ") + message.Text;
                    conversation.LastActivity = DateTimeOffset.Now;
                    var index = groups.IndexOf(conversation);
                    if (index > 0 && conversation != selected) groups.Move(index, 0);
                }

                if (selected != null && selected == conversation && !messages.Any(item => item.Id == message.Id))
                {
                    message.ApplyCurrentUser(currentUserId);
                    messages.Add(message);
                    MessagesList.ScrollIntoView(message);
                }
            });
        }

        private void NewDirectMessageButton_Click(object sender, RoutedEventArgs e)
        {
            DirectUserIdBox.Text = string.Empty;
            SelectedContactText.Text = "No phone contact selected";
            DirectMessageStatusText.Text = string.Empty;
            DirectMessagePane.Visibility = Visibility.Visible;
        }

        private void NewGroupButton_Click(object sender, RoutedEventArgs e)
        {
            GroupNameBox.Text = string.Empty;
            GroupDescriptionBox.Text = string.Empty;
            GroupShareToggle.IsOn = false;
            CreateGroupStatusText.Text = string.Empty;
            CreateGroupPane.Visibility = Visibility.Visible;
        }

        private async void ChooseContactButton_Click(object sender, RoutedEventArgs e)
        {
            var picker = new ContactPicker();
            picker.DesiredFieldsWithContactFieldType.Add(ContactFieldType.PhoneNumber);
            var contact = await picker.PickContactAsync();
            if (contact != null)
            {
                SelectedContactText.Text = contact.DisplayName;
            }
        }

        private void OverlayBackdrop_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            ((UIElement)sender).Visibility = Visibility.Collapsed;
        }

        // Keeps taps inside a dialog from reaching the backdrop's dismiss handler.
        private void OverlayCard_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            e.Handled = true;
        }

        private void CancelDirectMessageButton_Click(object sender, RoutedEventArgs e)
        {
            DirectMessagePane.Visibility = Visibility.Collapsed;
        }

        private void CancelCreateGroupButton_Click(object sender, RoutedEventArgs e)
        {
            CreateGroupPane.Visibility = Visibility.Collapsed;
        }

        private async void CreateGroupButton_Click(object sender, RoutedEventArgs e)
        {
            var name = GroupNameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                SetStatus("Enter a group name.");
                return;
            }

            try
            {
                var group = await api.CreateGroupAsync(name, GroupDescriptionBox.Text.Trim(), GroupShareToggle.IsOn);
                groups.Insert(0, group);
                CreateGroupPane.Visibility = Visibility.Collapsed;
                GroupsList.SelectedItem = group;
            }
            catch (Exception exception)
            {
                Diagnostics.Error("The group could not be created.", exception);
                SetStatus("The group could not be created.");
            }
        }

        private void StartDirectMessageButton_Click(object sender, RoutedEventArgs e)
        {
            var directUserId = DirectUserIdBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(directUserId))
            {
                SetStatus("Enter the contact's GroupMe user ID.");
                return;
            }

            if (string.Equals(directUserId, currentUserId, StringComparison.Ordinal))
            {
                SetStatus("Choose another GroupMe user.");
                return;
            }

            var contactName = SelectedContactText.Text == "No phone contact selected"
                ? directUserId
                : SelectedContactText.Text;
            var conversation = groups.FirstOrDefault(item => item.DirectUserId == directUserId);
            if (conversation == null)
            {
                conversation = new ChatGroup
                {
                    Id = "direct:" + directUserId,
                    DirectUserId = directUserId,
                    Name = contactName,
                    Description = "Direct message"
                };
                groups.Insert(0, conversation);
            }

            DirectMessagePane.Visibility = Visibility.Collapsed;
            GroupsList.SelectedItem = conversation;
        }

        private static bool TryGetToken(string responseData, out string token)
        {
            token = null;
            Uri callback;
            if (!Uri.TryCreate(responseData, UriKind.Absolute, out callback)) return false;
            token = GetParameter(callback.Query) ?? GetParameter(callback.Fragment.TrimStart('#'));
            return !string.IsNullOrWhiteSpace(token);
        }

        private static string GetParameter(string parameters)
        {
            var tokenPart = parameters.TrimStart('?', '#').Split('&').FirstOrDefault(part => part.StartsWith("access_token=", StringComparison.Ordinal));
            if (tokenPart == null) return null;
            return Uri.UnescapeDataString(tokenPart.Substring("access_token=".Length));
        }

        private void DiagnosticsButton_Click(object sender, RoutedEventArgs e)
        {
            OpenDiagnostics();
        }

        private void OpenDiagnostics()
        {
            Diagnostics.AcknowledgeCrash();
            RefreshDiagnosticsLog();
            DiagnosticsStatusText.Text = string.Empty;
            DiagnosticsPane.Visibility = Visibility.Visible;
        }

        private void RefreshDiagnosticsLog()
        {
            var log = Diagnostics.ReadLog();
            DiagnosticsLogText.Text = string.IsNullOrWhiteSpace(log) ? "No diagnostics have been recorded." : log;
        }

        private void CloseDiagnosticsButton_Click(object sender, RoutedEventArgs e)
        {
            DiagnosticsPane.Visibility = Visibility.Collapsed;
        }

        private void ClearDiagnosticsButton_Click(object sender, RoutedEventArgs e)
        {
            Diagnostics.Clear();
            RefreshDiagnosticsLog();
            DiagnosticsStatusText.Text = "Diagnostics cleared.";
        }

        private void CopyDiagnosticsButton_Click(object sender, RoutedEventArgs e)
        {
            var package = new DataPackage();
            package.SetText(Diagnostics.ReadLog());
            Clipboard.SetContent(package);
            DiagnosticsStatusText.Text = "Diagnostics copied to the clipboard.";
        }

        private void ShareDiagnosticsButton_Click(object sender, RoutedEventArgs e)
        {
            DataTransferManager.ShowShareUI();
        }

        private async void DiagnosticsShare_DataRequested(DataTransferManager sender, DataRequestedEventArgs args)
        {
            var request = args.Request;
            request.Data.Properties.Title = "Group10 diagnostics";
            request.Data.Properties.Description = "Group10 crash and error log";
            request.Data.SetText(Diagnostics.ReadLog());

            var deferral = request.GetDeferral();
            try
            {
                var file = await ApplicationData.Current.LocalFolder.TryGetItemAsync(Diagnostics.FileName) as StorageFile;
                if (file != null) request.Data.SetStorageItems(new IStorageItem[] { file });
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Attaching diagnostics file to share", exception);
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void SetStatus(string message)
        {
            if (CreateGroupPane.Visibility == Visibility.Visible)
            {
                CreateGroupStatusText.Text = message;
            }
            else if (DirectMessagePane.Visibility == Visibility.Visible)
            {
                DirectMessageStatusText.Text = message;
            }
            else if (AuthenticationPane.Visibility == Visibility.Visible)
            {
                StatusText.Text = message;
            }
            else
            {
                ConversationStatusText.Text = message;
            }
        }
    }
}
