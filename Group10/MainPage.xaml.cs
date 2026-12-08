using System;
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
        private GroupMeApiClient api;
        private PushClient push;
        private string currentUserId;

        public MainPage()
        {
            InitializeComponent();
            GroupsList.ItemsSource = groups;
            MessagesList.ItemsSource = messages;
            Loaded += async (sender, args) =>
            {
                DataTransferManager.GetForCurrentView().DataRequested += DiagnosticsShare_DataRequested;
                await RestoreSessionAsync();
                if (Diagnostics.HasPendingCrash) SetStatus("Group10 closed unexpectedly last time. Open Diagnostics to share the report.");
            };
            Unloaded += (sender, args) =>
            {
                DataTransferManager.GetForCurrentView().DataRequested -= DiagnosticsShare_DataRequested;
                if (push != null) push.Stop();
            };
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
                groups.Clear();
                foreach (var group in await api.GetGroupsAsync()) groups.Add(group);
                AuthenticationPane.Visibility = Visibility.Collapsed;
                AppShell.Visibility = Visibility.Visible;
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

        private async void GroupsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null || api == null) return;
            try
            {
                Diagnostics.Info("Opening " + (group.IsDirect ? "direct conversation " + group.DirectUserId : "group " + group.Id));
                messages.Clear();
                var loadedMessages = group.IsDirect
                    ? await api.GetDirectMessagesAsync(group.DirectUserId)
                    : await api.GetMessagesAsync(group.Id);
                foreach (var message in loadedMessages.Reverse()) messages.Add(message);
                Diagnostics.Info("Loaded " + loadedMessages.Count + " messages");
                ConversationTitle.Text = group.Name;
                SetStatus(group.Name);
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
            if (group == null || api == null || string.IsNullOrWhiteSpace(text)) return;
            try
            {
                if (group.IsDirect)
                {
                    await api.SendDirectMessageAsync(group.DirectUserId, text);
                }
                else
                {
                    await api.SendMessageAsync(group.Id, text);
                }
                MessageBox.Text = string.Empty;
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Message could not be sent.", exception);
                SetStatus("Message could not be sent.");
            }
        }

        private async void LikeMessageButton_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var message = button == null ? null : button.Tag as ChatMessage;
            var group = GroupsList.SelectedItem as ChatGroup;
            if (message == null || group == null || group.IsDirect || api == null) return;

            try
            {
                await api.LikeMessageAsync(group.Id, message.Id);
                button.IsEnabled = false;
                button.Content = "LIKED";
            }
            catch (Exception exception)
            {
                Diagnostics.Error("The message could not be liked.", exception);
                SetStatus("The message could not be liked.");
            }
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
                foreach (var message in olderMessages) messages.Insert(0, message);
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

        private void SignOutButton_Click(object sender, RoutedEventArgs e)
        {
            if (push != null) push.Dispose();
            push = null;
            tokenStore.ClearToken();
            api = null;
            currentUserId = null;
            groups.Clear();
            messages.Clear();
            ConversationTitle.Text = "Select a chat";
            AppShell.Visibility = Visibility.Collapsed;
            AuthenticationPane.Visibility = Visibility.Visible;
            SetStatus("Signed out.");
        }

        private async void Push_MessageReceived(object sender, ChatMessage message)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                var selected = GroupsList.SelectedItem as ChatGroup;
                if (selected == null) return;
                if (!selected.IsDirect && selected.Id == message.GroupId)
                {
                    messages.Add(message);
                    return;
                }

                var otherUserId = string.Equals(message.SenderId, currentUserId, StringComparison.Ordinal)
                    ? message.RecipientId
                    : message.SenderId;
                if (selected.IsDirect && selected.DirectUserId == otherUserId) messages.Add(message);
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
