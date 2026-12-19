using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.Contacts;
using Windows.ApplicationModel.DataTransfer;
using Windows.Security.Authentication.Web;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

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
        private Windows.Media.Playback.MediaPlayer mediaViewerPlayer;
        private Uri mediaViewerUri;
        private bool isNarrow;
        private bool showingConversation;
        private StorageFile pendingAttachment;
        private bool pendingAttachmentIsVideo;
        private bool pendingAttachmentIsFile;
        private readonly Dictionary<string, SharedFileInfo> fileInfoCache = new Dictionary<string, SharedFileInfo>();
        private readonly HashSet<string> fileLookupsTried = new HashSet<string>();
        private readonly DispatcherTimer conversationRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        private bool refreshingConversation;
        // GroupMe clients resend typing about every second and treat a few quiet seconds as stopped.
        private static readonly TimeSpan TypingSendInterval = TimeSpan.FromSeconds(1);
        private readonly DispatcherTimer typingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        // GroupMe doesn't always send a live event for new groups, so re-check the chat list now and then.
        private readonly DispatcherTimer chatListRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        private DateTimeOffset lastTypingSent;
        private string typingUserId;
        private bool mergeRefreshPending;
        private string lastReadReceiptSent;
        private string lastTileMessageId;
        private ChatMessage seenMessage;

        public MainPage()
        {
            InitializeComponent();
            GroupsList.ItemsSource = groups;
            MessagesList.ItemsSource = messages;
            DataTransferManager.GetForCurrentView().DataRequested += DiagnosticsShare_DataRequested;
            conversationRefreshTimer.Tick += async (sender, args) => await RefreshOpenConversationAsync();
            typingTimer.Tick += (sender, args) => HideTyping();
            chatListRefreshTimer.Tick += (sender, args) => { if (App.IsInForeground) ScheduleChatListRefresh(); };
            Application.Current.Resuming += App_Resuming;
            LinkText.LinkClicked = HandleLink;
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
            else OpenPendingConversation();
        }

        // Opens the chat from a tapped notification once the chat list is available.
        public void OpenPendingConversation()
        {
            var id = AppSession.PendingConversationId;
            if (id == null || api == null || groups.Count == 0) return;
            AppSession.PendingConversationId = null;
            var conversation = groups.FirstOrDefault(item => item.Id == id);
            if (conversation != null) OpenConversation(conversation);
        }

        protected override void OnNavigatedFrom(Windows.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            SystemNavigationManager.GetForCurrentView().BackRequested -= MainPage_BackRequested;
            CloseMediaViewer();
        }

        private static readonly System.Text.RegularExpressions.Regex JoinLinkPattern = new System.Text.RegularExpressions.Regex(
            @"^https?://(?:[a-z]+\.)?groupme\.com/join_group/(\d+)/([A-Za-z0-9_-]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // GroupMe share links join the group here instead of opening the browser.
        private bool HandleLink(Uri uri)
        {
            var match = JoinLinkPattern.Match(uri.AbsoluteUri);
            if (!match.Success || api == null) return false;
            var _ = JoinGroupFromLinkAsync(uri, match.Groups[1].Value, match.Groups[2].Value);
            return true;
        }

        private async Task JoinGroupFromLinkAsync(Uri link, string groupId, string shareToken)
        {
            var existing = groups.FirstOrDefault(item => !item.IsDirect && item.Id == groupId);
            if (existing != null)
            {
                OpenConversation(existing);
                return;
            }

            var confirm = new ContentDialog
            {
                Title = "Join group?",
                Content = "Join this GroupMe group using its share link?",
                PrimaryButtonText = "Join",
                SecondaryButtonText = "Cancel"
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

            try
            {
                SetStatus("Joining group...");
                var joined = await api.JoinGroupAsync(groupId, shareToken);
                Diagnostics.Info("Joined group " + groupId + " from a share link" + (joined == null ? " (waiting for approval)." : "."));
                if (joined == null)
                {
                    SetStatus("Your request to join was sent. A group admin needs to approve it.");
                    return;
                }
                joined.MembersLoaded = joined.Members != null && joined.Members.Count > 0;
                SetStatus("You joined " + joined.Name + ".");
                OpenConversation(joined);
            }
            catch (GroupMeApiException exception) when (exception.Message.IndexOf("device_verification", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // GroupMe only lets verified devices join through share links, so finish on GroupMe's website.
                Diagnostics.Info("GroupMe requires device verification to join group " + groupId + "; opening the share link in the browser.");
                SetStatus("GroupMe asks you to join this group on its website. Once you join, it will appear here.");
                await Windows.System.Launcher.LaunchUriAsync(link);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("The group could not be joined from its share link.", exception);
                SetStatus("The group could not be joined. " + (exception is GroupMeApiException ? exception.Message : string.Empty));
            }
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
            if (AppShell.Visibility != Visibility.Visible) AuthenticationPane.Visibility = Visibility.Visible;
            LoadingPane.Visibility = Visibility.Collapsed;
        }

        private async void SignInButton_Click(object sender, RoutedEventArgs e)
        {
            if (ClientConfiguration.GroupMeClientId == "REPLACE_WITH_GROUPME_CLIENT_ID")
            {
                SetStatus("GroupMe app registration has not been configured.");
                return;
            }

            // /oauth/authorize redirects through plain http, which the phone's broker rejects; open the login dialog directly.
            var authorization = new Uri("https://oauth.groupme.com/oauth/login_dialog?client_id=" + Uri.EscapeDataString(ClientConfiguration.GroupMeClientId));
            WebAuthenticationResult result;
            Diagnostics.Info("Sign-in started");
            try
            {
                result = await WebAuthenticationBroker.AuthenticateAsync(WebAuthenticationOptions.None, authorization, new Uri(ClientConfiguration.RedirectUri));
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Sign-in broker failed.", exception);
                SetStatus("GroupMe could not complete sign-in (" + exception.Message + ").");
                return;
            }

            Diagnostics.Info("Sign-in result " + result.ResponseStatus + "; http=" + result.ResponseErrorDetail + "; redirect=" + DescribeRedirect(result.ResponseData));
            string token;
            if (result.ResponseStatus == WebAuthenticationStatus.UserCancel)
            {
                SetStatus("Sign-in was cancelled.");
                return;
            }

            if (result.ResponseStatus != WebAuthenticationStatus.Success)
            {
                SetStatus("GroupMe could not complete sign-in (HTTP " + result.ResponseErrorDetail + ").");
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

        private string microsoftToken;
        private string signInVerificationCode;

        private async void MicrosoftSignInButton_Click(object sender, RoutedEventArgs e)
        {
            var state = Guid.NewGuid().ToString("N");
            WebAuthenticationResult result;
            Diagnostics.Info("Microsoft sign-in started");
            try
            {
                result = await WebAuthenticationBroker.AuthenticateAsync(WebAuthenticationOptions.None, MicrosoftSignIn.BuildAuthorizeUri(state), new Uri(MicrosoftSignIn.RedirectUri));
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Microsoft sign-in broker failed.", exception);
                SetStatus("Microsoft could not complete sign-in (" + exception.Message + ").");
                return;
            }

            Diagnostics.Info("Microsoft sign-in result " + result.ResponseStatus + "; http=" + result.ResponseErrorDetail + "; redirect=" + DescribeRedirect(result.ResponseData));
            if (result.ResponseStatus == WebAuthenticationStatus.UserCancel)
            {
                SetStatus("Sign-in was cancelled.");
                return;
            }

            if (result.ResponseStatus != WebAuthenticationStatus.Success)
            {
                SetStatus("Microsoft could not complete sign-in (HTTP " + result.ResponseErrorDetail + ").");
                return;
            }

            var error = MicrosoftSignIn.GetCallbackParameter(result.ResponseData, "error_description") ?? MicrosoftSignIn.GetCallbackParameter(result.ResponseData, "error");
            var token = MicrosoftSignIn.GetCallbackParameter(result.ResponseData, "access_token");
            if (error != null || token == null || MicrosoftSignIn.GetCallbackParameter(result.ResponseData, "state") != state)
            {
                Diagnostics.Info("Microsoft sign-in returned no token: " + (error ?? "missing or mismatched"));
                SetStatus(error ?? "Microsoft did not return a sign-in token. Try again.");
                return;
            }

            microsoftToken = token;
            SetSignInBusy(true);
            SetStatus("Signing in to GroupMe…");
            await RegisterMicrosoftAsync(null);
        }

        private async Task RegisterMicrosoftAsync(string verificationCode)
        {
            MicrosoftSignInResult result;
            try
            {
                result = await MicrosoftSignIn.RegisterAsync(microsoftToken, verificationCode);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("GroupMe Microsoft sign-in failed.", exception);
                EndMicrosoftSignIn("GroupMe could not sign you in with Microsoft (" + exception.Message + ").");
                return;
            }

            if (result.AccessToken != null)
            {
                Diagnostics.Info("Signed in with Microsoft");
                EndMicrosoftSignIn(string.Empty);
                tokenStore.SaveToken(result.AccessToken);
                await StartSessionAsync(result.AccessToken);
                return;
            }

            if (result.NeedsBirthday)
            {
                Diagnostics.Info("GroupMe Microsoft sign-in needs a birthday");
                EndMicrosoftSignIn("GroupMe needs to confirm your date of birth. Sign in once at web.groupme.com, then try again here.");
                return;
            }

            if (result.NeedsGroupMeAccount)
            {
                Diagnostics.Info("Microsoft account is not linked to GroupMe");
                EndMicrosoftSignIn("This Microsoft account isn't linked to a GroupMe account. Link it in the GroupMe app or at web.groupme.com (Profile > Linked accounts), then try again.");
                return;
            }

            if (result.VerificationCode == null || verificationCode != null)
            {
                Diagnostics.Info("GroupMe Microsoft sign-in returned no token");
                EndMicrosoftSignIn("GroupMe did not finish signing you in. Try again.");
                return;
            }

            signInVerificationCode = result.VerificationCode;
            await ShowSignInCodePaneAsync();
        }

        private async Task ShowSignInCodePaneAsync()
        {
            SignInCodeBox.Text = string.Empty;
            SignInCodeStatus.Text = string.Empty;
            SignInCodePrompt.Text = "GroupMe is sending a code to your phone.";
            SignInCodePane.Visibility = Visibility.Visible;
            SetStatus(string.Empty);
            await SendSignInCodeAsync();
            SignInCodeBox.Focus(FocusState.Programmatic);
        }

        private async Task SendSignInCodeAsync()
        {
            SignInCodeResend.IsEnabled = false;
            try
            {
                var hint = await MicrosoftSignIn.SendPinAsync(signInVerificationCode);
                Diagnostics.Info("GroupMe sign-in code sent");
                SignInCodePrompt.Text = string.IsNullOrWhiteSpace(hint)
                    ? "GroupMe sent a code to your phone. Enter it below."
                    : "GroupMe sent a code to " + hint + ". Enter it below.";
            }
            catch (Exception exception)
            {
                Diagnostics.Error("GroupMe sign-in code could not be sent.", exception);
                SignInCodeStatus.Text = "GroupMe couldn't send a code (" + exception.Message + ").";
            }
            finally
            {
                SignInCodeResend.IsEnabled = true;
            }
        }

        private async void SignInCodeButton_Click(object sender, RoutedEventArgs e)
        {
            var pin = SignInCodeBox.Text.Trim();
            if (pin.Length == 0 || signInVerificationCode == null)
            {
                SignInCodeStatus.Text = "Enter the code GroupMe sent you.";
                return;
            }

            SignInCodeButton.IsEnabled = false;
            SignInCodeStatus.Text = "Checking code…";
            MicrosoftSignInResult result;
            try
            {
                result = await MicrosoftSignIn.ConfirmPinAsync(signInVerificationCode, pin);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("GroupMe sign-in code was rejected.", exception);
                SignInCodeStatus.Text = "That code didn't work (" + exception.Message + ").";
                SignInCodeButton.IsEnabled = true;
                return;
            }

            SignInCodeButton.IsEnabled = true;
            SignInCodePane.Visibility = Visibility.Collapsed;
            if (result.AccessToken != null)
            {
                Diagnostics.Info("Signed in after code");
                EndMicrosoftSignIn(string.Empty);
                tokenStore.SaveToken(result.AccessToken);
                await StartSessionAsync(result.AccessToken);
                return;
            }

            SetStatus("Signing in to GroupMe…");
            if (passwordSignInUser != null) await AttemptPasswordSignInAsync(result.VerificationCode);
            else await RegisterMicrosoftAsync(result.VerificationCode);
        }

        private string passwordSignInUser;
        private string passwordSignInPassword;

        private void PasswordSignInButton_Click(object sender, RoutedEventArgs e)
        {
            PasswordSignInPassword.Password = string.Empty;
            PasswordSignInStatus.Text = string.Empty;
            PasswordSignInSubmit.IsEnabled = true;
            PasswordSignInPane.Visibility = Visibility.Visible;
            PasswordSignInUser.Focus(FocusState.Programmatic);
        }

        private void PasswordSignInField_KeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            if (sender == PasswordSignInUser) PasswordSignInPassword.Focus(FocusState.Programmatic);
            else PasswordSignInSubmit_Click(sender, e);
        }

        private async void PasswordSignInSubmit_Click(object sender, RoutedEventArgs e)
        {
            var user = MicrosoftSignIn.NormalizeUsername(PasswordSignInUser.Text);
            var password = PasswordSignInPassword.Password;
            if (user.Length == 0 || password.Length == 0)
            {
                PasswordSignInStatus.Text = "Enter your phone number or email and your password.";
                return;
            }

            if (!PasswordSignInSubmit.IsEnabled) return;
            passwordSignInUser = user;
            passwordSignInPassword = password;
            PasswordSignInSubmit.IsEnabled = false;
            SetSignInBusy(true);
            PasswordSignInStatus.Text = "Signing in…";
            Diagnostics.Info("Password sign-in started (" + (user.Contains("@") ? "email" : "phone") + ")");
            await AttemptPasswordSignInAsync(null);
        }

        private async Task AttemptPasswordSignInAsync(string verificationCode)
        {
            MicrosoftSignInResult result;
            try
            {
                result = await MicrosoftSignIn.SignInWithPasswordAsync(passwordSignInUser, passwordSignInPassword, verificationCode);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("GroupMe password sign-in failed.", exception);
                var rejected = (exception as GroupMeApiException)?.StatusCode == System.Net.HttpStatusCode.Unauthorized;
                EndPasswordSignIn(rejected
                    ? "GroupMe didn't accept that phone number, email or password."
                    : "GroupMe could not sign you in (" + exception.Message + ").");
                return;
            }

            if (result.AccessToken != null)
            {
                Diagnostics.Info("Signed in with password");
                PasswordSignInPassword.Password = string.Empty;
                PasswordSignInPane.Visibility = Visibility.Collapsed;
                EndMicrosoftSignIn(string.Empty);
                tokenStore.SaveToken(result.AccessToken);
                await StartSessionAsync(result.AccessToken);
                return;
            }

            if (result.VerificationCode == null || verificationCode != null)
            {
                Diagnostics.Info("GroupMe password sign-in returned no token");
                EndPasswordSignIn("GroupMe did not finish signing you in. Try again.");
                return;
            }

            Diagnostics.Info("GroupMe password sign-in needs a code");
            PasswordSignInPassword.Password = string.Empty;
            PasswordSignInPane.Visibility = Visibility.Collapsed;
            signInVerificationCode = result.VerificationCode;
            await ShowSignInCodePaneAsync();
        }

        private void EndPasswordSignIn(string status)
        {
            EndMicrosoftSignIn(string.Empty);
            PasswordSignInSubmit.IsEnabled = true;
            if (PasswordSignInPane.Visibility == Visibility.Visible) PasswordSignInStatus.Text = status;
            else SetStatus(status);
        }

        private void PasswordSignInCancel_Click(object sender, RoutedEventArgs e)
        {
            PasswordSignInPane.Visibility = Visibility.Collapsed;
            PasswordSignInPassword.Password = string.Empty;
            EndMicrosoftSignIn(string.Empty);
        }

        private void SignInCodeBox_KeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            SignInCodeButton_Click(sender, e);
        }

        private async void SignInCodeResend_Click(object sender, RoutedEventArgs e)
        {
            SignInCodeStatus.Text = string.Empty;
            await SendSignInCodeAsync();
        }

        private void SignInCodeCancel_Click(object sender, RoutedEventArgs e)
        {
            SignInCodePane.Visibility = Visibility.Collapsed;
            EndMicrosoftSignIn("Sign-in was cancelled.");
        }

        private void EndMicrosoftSignIn(string status)
        {
            microsoftToken = null;
            signInVerificationCode = null;
            passwordSignInUser = null;
            passwordSignInPassword = null;
            SetSignInBusy(false);
            SetStatus(status);
        }

        private void SetSignInBusy(bool busy)
        {
            MicrosoftSignInButton.IsEnabled = !busy;
            PasswordSignInButton.IsEnabled = !busy;
            SignInButton.IsEnabled = !busy;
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
                push.MessageChanged += Push_MessageChanged;
                push.LikesChanged += Push_LikesChanged;
                push.Typing += Push_Typing;
                push.ReadReceiptReceived += Push_ReadReceiptReceived;
                push.Connected += Push_Connected;
                push.OtherUserEvent += Push_OtherUserEvent;
                _ = push.StartAsync(user.Id);
                chatListRefreshTimer.Start();
                _ = push.WatchConversationAsync(PushClient.ConversationChannel(GroupsList.SelectedItem as ChatGroup, currentUserId));
                BackgroundSync.RememberUser(user.Id);
                await BackgroundSync.UpdateRegistrationAsync();
                OpenPendingConversation();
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
            // While the app is off screen, leave new messages for the background check to toast.
            if (App.IsInForeground) BackgroundSync.MarkSeen(groups);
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
            if (e.ClickedItem != GroupsList.SelectedItem) return;
            BackgroundSync.ClearToasts((ChatGroup)e.ClickedItem);
            ShowConversation();
        }

        private void ConversationBackButton_Click(object sender, RoutedEventArgs e)
        {
            ShowChatList();
        }

        private void MainPage_BackRequested(object sender, BackRequestedEventArgs e)
        {
            if (e.Handled) return;
            if (MediaViewerPane.Visibility == Visibility.Visible) CloseMediaViewer();
            else if (SignInCodePane.Visibility == Visibility.Visible) SignInCodeCancel_Click(null, null);
            else if (PasswordSignInPane.Visibility == Visibility.Visible) PasswordSignInCancel_Click(null, null);
            else if (DiagnosticsPane.Visibility == Visibility.Visible) DiagnosticsPane.Visibility = Visibility.Collapsed;
            else if (DirectMessagePane.Visibility == Visibility.Visible) DirectMessagePane.Visibility = Visibility.Collapsed;
            else if (CreateGroupPane.Visibility == Visibility.Visible) CreateGroupPane.Visibility = Visibility.Collapsed;
            else if (AddPeoplePane.Visibility == Visibility.Visible) AddPeoplePane.Visibility = Visibility.Collapsed;
            else if (JoinRequestsPane.Visibility == Visibility.Visible) JoinRequestsPane.Visibility = Visibility.Collapsed;
            else if (MembersPane.Visibility == Visibility.Visible) MembersPane.Visibility = Visibility.Collapsed;
            else if (isNarrow && showingConversation) ShowChatList();
            else return;
            e.Handled = true;
        }

        private async void GroupsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null || api == null) return;
            BackgroundSync.ClearToasts(group);
            ConversationTitle.Text = group.Name;
            ConversationInitials.Text = group.Initials;
            ConversationAvatar.ImageSource = group.Avatar;
            AddGroupMemberButton.Visibility = group.IsDirect ? Visibility.Collapsed : Visibility.Visible;
            GroupMoreButton.Visibility = AddGroupMemberButton.Visibility;
            UpdateGroupMenu(group);
            EmptyConversationText.Visibility = Visibility.Collapsed;
            JoinRequestsBanner.Visibility = Visibility.Collapsed;
            joinRequests.Clear();
            ClearPendingAttachment();
            UpdateMessageRequestPanel(group);
            ShowConversation();
            HideTyping();
            seenMessage = null;
            lastReadReceiptSent = null;
            if (push != null) _ = push.WatchConversationAsync(PushClient.ConversationChannel(group, currentUserId));
            try
            {
                Diagnostics.Info("Opening " + (group.IsDirect ? "direct conversation " + group.DirectUserId : "group " + group.Id));
                messages.Clear();
                var loadedMessages = group.IsDirect
                    ? await api.GetDirectMessagesAsync(group.DirectUserId)
                    : await api.GetMessagesAsync(group.Id);
                if (GroupsList.SelectedItem != group) return;
                foreach (var message in loadedMessages.Reverse())
                {
                    AppSession.Remember(message.SenderId, message.SenderName, message.AvatarUrl);
                    AddMessage(message);
                }
                ResolveFileNames(group);
                conversationRefreshTimer.Start();
                ApplyReadReceipt((loadedMessages as DirectMessageList)?.ReadReceipt);
                SendReadReceipt(group);
                Diagnostics.Info("Loaded " + loadedMessages.Count + " messages");
                SetStatus(loadedMessages.Count == 0 ? "No messages yet." : string.Empty);
                if (messages.Count > 0) MessagesList.ScrollIntoView(messages[messages.Count - 1]);
                if (!group.IsDirect) _ = LoadGroupDetailsAsync(group);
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
            var attachment = pendingAttachment;
            var isVideo = pendingAttachmentIsVideo;
            var isFile = pendingAttachmentIsFile;
            if (group == null || api == null || (string.IsNullOrWhiteSpace(text) && attachment == null)) return;
            SendButton.IsEnabled = false;
            AttachButton.IsEnabled = false;
            try
            {
                string imageUrl = null;
                VideoUpload video = null;
                string fileId = null;
                if (attachment != null && isFile)
                {
                    SetStatus("Uploading file...");
                    var conversationId = group.IsDirect ? JsonReader.DirectConversationId(currentUserId, group.DirectUserId) : group.Id;
                    using (var stream = await attachment.OpenStreamForReadAsync())
                    {
                        fileId = await api.UploadFileAsync(stream, attachment.Name, attachment.ContentType, conversationId, () => SetStatus("Processing file..."));
                    }
                    Diagnostics.Info("Uploaded file " + fileId);
                }
                else if (attachment != null && isVideo)
                {
                    SetStatus("Uploading video...");
                    var conversationId = group.IsDirect ? JsonReader.DirectConversationId(currentUserId, group.DirectUserId) : group.Id;
                    using (var stream = await attachment.OpenStreamForReadAsync())
                    {
                        video = await api.UploadVideoAsync(stream, attachment.Name, attachment.ContentType, conversationId, () => SetStatus("Processing video..."));
                    }
                }
                else if (attachment != null)
                {
                    SetStatus("Uploading photo...");
                    imageUrl = await UploadPhotoAsync(attachment);
                }

                var sent = group.IsDirect
                    ? await api.SendDirectMessageAsync(group.DirectUserId, text, imageUrl, video, fileId)
                    : await api.SendMessageAsync(group.Id, text, imageUrl, video, fileId);
                MessageBox.Text = string.Empty;
                if (sent != null)
                {
                    UpdateConversationPreview(group, sent);
                    if (GroupsList.SelectedItem == group && AddMessage(sent)) MessagesList.ScrollIntoView(sent);
                    if (sent.FileId != null) ResolveFileNames(group);
                }
                else
                {
                    await RefreshOpenConversationAsync();
                }
                ClearPendingAttachment();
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
                AttachButton.IsEnabled = true;
            }
        }

        private static readonly string[] PhotoExtensions = { ".jpg", ".jpeg", ".png", ".gif", ".bmp" };
        private static readonly string[] VideoExtensions = { ".mp4", ".mov", ".m4v", ".3gp", ".wmv", ".avi" };

        private async void AttachPhotoItem_Click(object sender, RoutedEventArgs e)
        {
            var file = await PickFileAsync(Windows.Storage.Pickers.PickerLocationId.PicturesLibrary, PhotoExtensions);
            if (file != null) await AttachPhotoAsync(file);
        }

        private async void AttachVideoItem_Click(object sender, RoutedEventArgs e)
        {
            var file = await PickFileAsync(Windows.Storage.Pickers.PickerLocationId.VideosLibrary, VideoExtensions);
            if (file != null) await AttachVideoAsync(file);
        }

        private async void AttachFileItem_Click(object sender, RoutedEventArgs e)
        {
            var file = await PickFileAsync(Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary, "*");
            if (file != null) await AttachFileAsync(file);
        }

        private async Task AttachPhotoAsync(StorageFile file)
        {
            var preview = new Windows.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 112 };
            using (var stream = await file.OpenReadAsync()) await preview.SetSourceAsync(stream);
            ShowPendingAttachment(file, false, preview);
        }

        private async Task AttachVideoAsync(StorageFile file)
        {
            Windows.UI.Xaml.Media.Imaging.BitmapImage preview = null;
            try
            {
                using (var thumbnail = await file.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.VideosView, 112))
                {
                    if (thumbnail != null)
                    {
                        preview = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                        await preview.SetSourceAsync(thumbnail);
                    }
                }
            }
            catch (Exception exception)
            {
                Diagnostics.Info("Video thumbnail unavailable: " + exception.Message);
            }
            ShowPendingAttachment(file, true, preview);
        }

        private async Task AttachFileAsync(StorageFile file)
        {
            var properties = await file.GetBasicPropertiesAsync();
            if (properties.Size > (ulong)GroupMeApiClient.MaxFileBytes)
            {
                SetStatus("Files must be 50 MB or smaller.");
                return;
            }
            ShowPendingAttachment(file, false, null);
            pendingAttachmentIsFile = true;
            PendingFileBadge.Visibility = Visibility.Visible;
            PendingAttachmentText.Text = file.Name + " \u00B7 " + SharedFileInfo.FormatSize((long)properties.Size);
        }

        private bool CanAcceptDrop
        {
            get { return GroupsList.SelectedItem is ChatGroup && api != null && AttachButton.IsEnabled && ComposerGrid.Visibility == Visibility.Visible; }
        }

        private void ConversationPanel_DragOver(object sender, DragEventArgs e)
        {
            if (!CanAcceptDrop || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Attach to message";
        }

        // Dropped photos and videos go through GroupMe's photo and video services, like the matching attach options; anything else is sent as a file.
        private async void ConversationPanel_Drop(object sender, DragEventArgs e)
        {
            if (!CanAcceptDrop || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var deferral = e.GetDeferral();
            try
            {
                var items = await e.DataView.GetStorageItemsAsync();
                var file = items.OfType<StorageFile>().FirstOrDefault();
                if (file == null)
                {
                    SetStatus("Folders can't be attached. Drop a single file.");
                    return;
                }
                var extension = (file.FileType ?? string.Empty).ToLowerInvariant();
                if (PhotoExtensions.Contains(extension)) await AttachPhotoAsync(file);
                else if (VideoExtensions.Contains(extension)) await AttachVideoAsync(file);
                else await AttachFileAsync(file);
                if (items.Count > 1) SetStatus("Only the first file was attached.");
                MessageBox.Focus(FocusState.Programmatic);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Dropped file could not be attached.", exception);
                SetStatus("The dropped file could not be attached.");
            }
            finally
            {
                deferral.Complete();
            }
        }
        private static async Task<StorageFile> PickFileAsync(Windows.Storage.Pickers.PickerLocationId location, params string[] extensions)
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                SuggestedStartLocation = location,
                ViewMode = Windows.Storage.Pickers.PickerViewMode.Thumbnail
            };
            foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);
            return await picker.PickSingleFileAsync();
        }

        private void ShowPendingAttachment(StorageFile file, bool isVideo, ImageSource preview)
        {
            pendingAttachment = file;
            pendingAttachmentIsVideo = isVideo;
            pendingAttachmentIsFile = false;
            PendingFileBadge.Visibility = Visibility.Collapsed;
            PendingAttachmentImage.Source = preview;
            PendingVideoBadge.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
            PendingAttachmentText.Text = file.Name;
            PendingAttachmentPanel.Visibility = Visibility.Visible;
        }

        private void RemovePendingAttachmentButton_Click(object sender, RoutedEventArgs e)
        {
            ClearPendingAttachment();
        }

        private void ClearPendingAttachment()
        {
            pendingAttachment = null;
            pendingAttachmentIsVideo = false;
            pendingAttachmentIsFile = false;
            PendingFileBadge.Visibility = Visibility.Collapsed;
            PendingAttachmentImage.Source = null;
            PendingVideoBadge.Visibility = Visibility.Collapsed;
            PendingAttachmentPanel.Visibility = Visibility.Collapsed;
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

        private string FileConversationId(ChatGroup group)
        {
            return group.IsDirect ? JsonReader.DirectConversationId(currentUserId, group.DirectUserId) : group.Id;
        }

        // Shared files only carry an id, so names and sizes are looked up in one batch per conversation.
        private async void ResolveFileNames(ChatGroup group)
        {
            if (group == null || api == null) return;
            foreach (var message in messages)
            {
                SharedFileInfo known;
                if (message.FileId != null && message.FileInfo == null && fileInfoCache.TryGetValue(message.FileId, out known)) message.FileInfo = known;
            }
            var ids = messages.Where(item => item.FileId != null && item.FileInfo == null && fileLookupsTried.Add(item.FileId)).Select(item => item.FileId).Distinct().ToList();
            if (ids.Count == 0) return;
            try
            {
                var found = await api.GetFileInfoAsync(FileConversationId(group), ids);
                Diagnostics.Info("File details: " + found.Count + " of " + ids.Count);
                foreach (var pair in found) fileInfoCache[pair.Key] = pair.Value;
                foreach (var message in messages)
                {
                    SharedFileInfo info;
                    if (message.FileId != null && found.TryGetValue(message.FileId, out info)) message.FileInfo = info;
                }
            }
            catch (Exception exception)
            {
                foreach (var id in ids) fileLookupsTried.Remove(id);
                Diagnostics.Info("File details unavailable (" + exception.Message + ")");
            }
        }

        private async void MessageFile_Click(object sender, RoutedEventArgs e)
        {
            var message = (sender as FrameworkElement)?.Tag as ChatMessage;
            var group = GroupsList.SelectedItem as ChatGroup;
            if (message == null || message.FileId == null || group == null || api == null) return;
            try
            {
                var name = SafeFileName(message.FileInfo?.Name) ?? "file";
                var cache = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("Files", CreationCollisionOption.OpenIfExists);
                var folder = await cache.CreateFolderAsync(SafeFileName(message.FileId) ?? "file", CreationCollisionOption.OpenIfExists);
                var file = await folder.TryGetItemAsync(name) as StorageFile;
                if (file == null)
                {
                    SetStatus("Downloading " + name + "...");
                    var bytes = await api.DownloadFileAsync(FileConversationId(group), message.FileId);
                    file = await folder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteBytesAsync(file, bytes);
                }
                SetStatus(string.Empty);
                if (!await Windows.System.Launcher.LaunchFileAsync(file))
                {
                    await Windows.System.Launcher.LaunchFileAsync(file, new Windows.System.LauncherOptions { DisplayApplicationPicker = true });
                }
            }
            catch (Exception exception)
            {
                Diagnostics.Error("File could not be opened.", exception);
                SetStatus("File could not be opened. " + (exception is GroupMeApiException ? exception.Message : string.Empty));
            }
        }

        private static async void ClearFileCache()
        {
            try
            {
                var folder = await ApplicationData.Current.LocalCacheFolder.TryGetItemAsync("Files");
                if (folder != null) await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch (Exception exception)
            {
                Diagnostics.Info("Downloaded files could not be cleared (" + exception.Message + ")");
            }
        }

        private static string SafeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var invalid = System.IO.Path.GetInvalidFileNameChars();
            var safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
            return safe.Length == 0 ? null : (safe.Length > 120 ? safe.Substring(safe.Length - 120) : safe);
        }

        private void MessageImage_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            var message = (sender as FrameworkElement)?.Tag as ChatMessage;
            if (message == null) return;
            Uri uri;
            if (message.HasVideo && Uri.TryCreate(message.VideoUrl, UriKind.Absolute, out uri)) ShowVideo(uri);
            else if (Uri.TryCreate(message.ImageUrl, UriKind.Absolute, out uri)) ShowImage(uri);
        }

        private void ShowImage(Uri uri)
        {
            PrepareMediaViewer(uri);
            MediaViewerScroller.Visibility = Visibility.Visible;
            MediaViewerScroller.ChangeView(0, 0, 1f, true);
            FitMediaViewerImage();
            var bitmap = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
            bitmap.ImageOpened += (s, a) => MediaViewerProgress.IsActive = false;
            bitmap.ImageFailed += (s, a) =>
            {
                Diagnostics.Info("Photo could not be opened: " + a.ErrorMessage);
                ShowMediaViewerError("This photo could not be loaded.");
            };
            bitmap.UriSource = uri;
            MediaViewerImage.Source = bitmap;
        }

        private void ShowVideo(Uri uri)
        {
            PrepareMediaViewer(uri);
            if (mediaViewerPlayer == null)
            {
                mediaViewerPlayer = new Windows.Media.Playback.MediaPlayer { AutoPlay = true };
                mediaViewerPlayer.MediaOpened += (s, a) => RunOnUi(() => MediaViewerProgress.IsActive = false);
                mediaViewerPlayer.MediaFailed += (s, a) => RunOnUi(() =>
                {
                    if (MediaViewerPane.Visibility != Visibility.Visible) return;
                    Diagnostics.Info("Video could not be played: " + a.Error + " " + a.ErrorMessage);
                    ShowMediaViewerError("This video could not be played. Try opening it in the browser.");
                });
                MediaViewerVideo.SetMediaPlayer(mediaViewerPlayer);
            }
            MediaViewerVideo.Visibility = Visibility.Visible;
            mediaViewerPlayer.Source = Windows.Media.Core.MediaSource.CreateFromUri(uri);
        }

        private void PrepareMediaViewer(Uri uri)
        {
            StopMediaViewerVideo();
            mediaViewerUri = uri;
            MediaViewerImage.Source = null;
            MediaViewerScroller.Visibility = Visibility.Collapsed;
            MediaViewerVideo.Visibility = Visibility.Collapsed;
            MediaViewerErrorText.Visibility = Visibility.Collapsed;
            MediaViewerProgress.IsActive = true;
            MediaViewerPane.Visibility = Visibility.Visible;
        }

        private void ShowMediaViewerError(string text)
        {
            MediaViewerProgress.IsActive = false;
            MediaViewerErrorText.Text = text;
            MediaViewerErrorText.Visibility = Visibility.Visible;
        }

        private void CloseMediaViewer()
        {
            StopMediaViewerVideo();
            MediaViewerImage.Source = null;
            MediaViewerProgress.IsActive = false;
            MediaViewerPane.Visibility = Visibility.Collapsed;
        }

        private void StopMediaViewerVideo()
        {
            if (mediaViewerPlayer == null) return;
            mediaViewerPlayer.Pause();
            mediaViewerPlayer.Source = null;
        }

        private void RunOnUi(Action action)
        {
            var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => action());
        }

        private void FitMediaViewerImage()
        {
            if (MediaViewerScroller.ViewportWidth <= 0) return;
            MediaViewerImage.Width = MediaViewerScroller.ViewportWidth;
            MediaViewerImage.Height = MediaViewerScroller.ViewportHeight;
        }

        private void MediaViewerScroller_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            FitMediaViewerImage();
        }

        private void MediaViewerImage_DoubleTapped(object sender, Windows.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
        {
            if (MediaViewerScroller.ZoomFactor > 1.05f)
            {
                MediaViewerScroller.ChangeView(0, 0, 1f);
                return;
            }
            var point = e.GetPosition(MediaViewerImage);
            const float zoom = 2.5f;
            MediaViewerScroller.ChangeView(point.X * zoom - MediaViewerScroller.ViewportWidth / 2, point.Y * zoom - MediaViewerScroller.ViewportHeight / 2, zoom);
        }

        private void CloseMediaViewerButton_Click(object sender, RoutedEventArgs e)
        {
            CloseMediaViewer();
        }

        private async void OpenMediaInBrowserButton_Click(object sender, RoutedEventArgs e)
        {
            var uri = mediaViewerUri;
            CloseMediaViewer();
            if (uri != null) await Windows.System.Launcher.LaunchUriAsync(uri);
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
                ResolveFileNames(conversation);
                SetStatus(olderMessages.Count == 0 ? "No older messages." : "Older messages loaded.");
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Older messages could not be loaded.", exception);
                SetStatus("Older messages could not be loaded.");
            }
        }

        private static bool IsMobile
        {
            get { return Windows.System.Profile.AnalyticsInfo.VersionInfo.DeviceFamily == "Windows.Mobile"; }
        }

        private void AddGroupMemberButton_Click(object sender, RoutedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null || group.IsDirect || api == null)
            {
                SetStatus("Select a group before adding people.");
                return;
            }

            var memberIds = new HashSet<string>(group.Members.Select(member => member.UserId).Where(id => !string.IsNullOrEmpty(id)));
            var candidates = groups.Where(item => item.IsDirect && !item.Id.StartsWith("direct:") && !memberIds.Contains(item.DirectUserId)).OrderBy(item => item.Name).ToList();
            AddPeopleList.ItemsSource = candidates;
            AddPeopleList.Visibility = candidates.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            AddPeopleChatsHeader.Visibility = AddPeopleList.Visibility;
            // Windows 10 desktop has no built-in contact picker, so it would only offer to find one in the Store.
            AddPeoplePickContactButton.Visibility = IsMobile ? Visibility.Visible : Visibility.Collapsed;
            AddPeopleTitle.Text = "Add people to " + group.Name;
            AddPeopleNameBox.Text = string.Empty;
            AddPeopleContactBox.Text = string.Empty;
            AddPeopleStatusText.Text = string.Empty;
            AddPeopleInviteButton.IsEnabled = true;
            AddPeoplePane.Visibility = Visibility.Visible;
        }

        private async void AddPeopleList_ItemClick(object sender, ItemClickEventArgs e)
        {
            var person = e.ClickedItem as ChatGroup;
            if (person != null) await AddPeopleAsync(person.Name, person.DirectUserId, null, null);
        }

        private async void AddPeoplePickContactButton_Click(object sender, RoutedEventArgs e)
        {
            var picker = new ContactPicker();
            picker.DesiredFieldsWithContactFieldType.Add(ContactFieldType.PhoneNumber);
            picker.DesiredFieldsWithContactFieldType.Add(ContactFieldType.Email);
            Contact contact;
            try
            {
                contact = await picker.PickContactAsync();
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Contact picker failed.", exception);
                AddPeopleStatusText.Text = "Contacts couldn't be opened. Enter a phone number or email instead.";
                return;
            }
            if (contact == null) return;
            AddPeopleNameBox.Text = contact.DisplayName ?? string.Empty;
            var phone = contact.Phones.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Number));
            var email = contact.Emails.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Address));
            AddPeopleContactBox.Text = phone != null ? phone.Number : email != null ? email.Address : string.Empty;
            AddPeopleStatusText.Text = phone == null && email == null ? "That contact has no phone number or email." : string.Empty;
        }

        private async void AddPeopleInviteButton_Click(object sender, RoutedEventArgs e)
        {
            var name = AddPeopleNameBox.Text.Trim();
            var contact = AddPeopleContactBox.Text.Trim();
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(contact))
            {
                AddPeopleStatusText.Text = "Enter a name and a phone number or email.";
                return;
            }

            var isEmail = contact.Contains("@");
            if (!isEmail && contact.Count(char.IsDigit) < 7)
            {
                AddPeopleStatusText.Text = "Enter a valid phone number or email.";
                return;
            }
            await AddPeopleAsync(name, null, isEmail ? null : contact, isEmail ? contact : null);
        }

        private async Task AddPeopleAsync(string name, string userId, string phoneNumber, string email)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null || group.IsDirect || api == null) return;
            AddPeopleInviteButton.IsEnabled = false;
            AddPeopleStatusText.Text = string.Empty;
            try
            {
                AddPeopleStatusText.Text = "Adding " + name + "\u2026";
                var added = await api.AddMemberAsync(group.Id, name, userId, phoneNumber, email);
                Diagnostics.Info("Add member to group " + group.Id + ": " + (added == true ? "added" : added == false ? "refused by GroupMe" : "not confirmed"));
                if (added == false)
                {
                    AddPeopleStatusText.Text = "GroupMe didn't add " + name + " to " + group.Name + ".";
                    return;
                }
                AddPeoplePane.Visibility = Visibility.Collapsed;
                ConversationStatusText.Text = added == true
                    ? name + " was added to " + group.Name + "."
                    : "Asked GroupMe to add " + name + " to " + group.Name + ".";
                group.MembersLoaded = false;
                _ = LoadGroupDetailsAsync(group);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("The person could not be added.", exception);
                AddPeopleStatusText.Text = name + " couldn't be added. Check the details and try again.";
            }
            finally
            {
                AddPeopleInviteButton.IsEnabled = true;
            }
        }

        private void CancelAddPeopleButton_Click(object sender, RoutedEventArgs e)
        {
            AddPeoplePane.Visibility = Visibility.Collapsed;
        }

        private void SignOut()
        {
            conversationRefreshTimer.Stop();
            chatListRefreshTimer.Stop();
            HideTyping();
            seenMessage = null;
            lastReadReceiptSent = null;
            if (push != null) push.Dispose();
            push = null;
            tokenStore.ClearToken();
            BackgroundSync.Reset();
            api = null;
            currentUserId = null;
            AppSession.Clear();
            ShowProfile(null);
            groups.Clear();
            messages.Clear();
            fileInfoCache.Clear();
            fileLookupsTried.Clear();
            ClearFileCache();
            ConversationTitle.Text = "Select a chat";
            AddGroupMemberButton.Visibility = Visibility.Collapsed;
            GroupMoreButton.Visibility = Visibility.Collapsed;
            ConversationInitials.Text = string.Empty;
            ConversationAvatar.ImageSource = null;
            EmptyConversationText.Visibility = Visibility.Visible;
            showingConversation = false;
            MembersPane.Visibility = Visibility.Collapsed;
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

                if (conversation == null && !isDirect && !string.IsNullOrWhiteSpace(message.GroupId))
                {
                    Diagnostics.Info("Live message for a group not in the list; refreshing chats");
                    ScheduleChatListRefresh();
                }
                if (conversation != null) UpdateConversationPreview(conversation, message);
                UpdateTileForMessage(conversation, message, selected == conversation && (!isNarrow || showingConversation));

                if (selected != null && selected == conversation && AddMessage(message))
                {
                    MessagesList.ScrollIntoView(message);
                    if (message.FileId != null) ResolveFileNames(selected);
                    if (message.SenderId == typingUserId) HideTyping();
                    if (!message.IsMine) SendReadReceipt(selected);
                }
            });
        }

        // Shows a received message on the Start tile; chats that aren't open also add to the badge.
        private void UpdateTileForMessage(ChatGroup conversation, ChatMessage message, bool isOpen)
        {
            if (conversation == null || message.IsSystem || string.IsNullOrEmpty(message.Id) || message.Id == lastTileMessageId) return;
            if (string.Equals(message.SenderId, currentUserId, StringComparison.Ordinal)) return;
            lastTileMessageId = message.Id;
            var text = string.IsNullOrWhiteSpace(message.Text) ? "Sent an attachment" : message.Text;
            var body = conversation.IsDirect ? text : message.SenderName + ": " + text;
            LiveTile.ShowMessage(conversation.Name, body);
            if (isOpen && App.IsInForeground)
            {
                Diagnostics.Info("Live tile updated from live update");
                return;
            }
            LiveTile.AddUnread(conversation.Id, 1);
            Diagnostics.Info("Live tile updated from live update; badge +1");
            if (!App.IsInForeground) BackgroundSync.ShowMessageToast(conversation, conversation.Name, body);
            // Already counted here, so the background check shouldn't count it again.
            BackgroundSync.MarkSeen(conversation, message.Id);
        }

        private async void Push_MessageChanged(object sender, ChatMessage message)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => UpdateMessage(message));
        }

        private async void Push_LikesChanged(object sender, ChatMessage line)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                var existing = messages.FirstOrDefault(item => item.Id == line.Id);
                if (existing != null) existing.SetLikes(line.FavoritedBy, currentUserId);
            });
        }

        private async void Push_Typing(object sender, string userId)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                var conversation = GroupsList.SelectedItem as ChatGroup;
                if (conversation == null) return;
                var name = conversation.IsDirect && userId == conversation.DirectUserId ? conversation.Name : AppSession.Lookup(userId).Name;
                typingUserId = userId;
                TypingText.Text = name + " is typing\u2026";
                TypingText.Visibility = Visibility.Visible;
                typingTimer.Stop();
                typingTimer.Start();
            });
        }

        private async void Push_ReadReceiptReceived(object sender, ReadReceipt receipt)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => ApplyReadReceipt(receipt));
        }

        private void HideTyping()
        {
            typingTimer.Stop();
            typingUserId = null;
            TypingText.Visibility = Visibility.Collapsed;
        }

        private void MessageBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (push == null || GroupsList.SelectedItem == null || string.IsNullOrWhiteSpace(MessageBox.Text)) return;
            var now = DateTimeOffset.UtcNow;
            if (now - lastTypingSent < TypingSendInterval) return;
            lastTypingSent = now;
            _ = push.SendTypingAsync();
        }

        // Marks the newest message from the other person as seen, like GroupMe's own apps do for direct messages.
        private async void SendReadReceipt(ChatGroup conversation)
        {
            if (conversation == null || !conversation.IsDirect || api == null || GroupsList.SelectedItem != conversation) return;
            if (isNarrow && !showingConversation) return;
            var latest = messages.LastOrDefault(item => !item.IsMine && !item.IsSystem);
            if (latest == null || latest.Id == lastReadReceiptSent) return;
            lastReadReceiptSent = latest.Id;
            try
            {
                await api.MarkDirectMessagesReadAsync(JsonReader.DirectConversationId(currentUserId, conversation.DirectUserId), latest.Id);
            }
            catch (Exception exception)
            {
                Diagnostics.Info("Read receipt could not be sent (" + exception.GetType().Name + ")");
            }
        }

        // Shows "Seen" under my newest message the other person has read.
        private void ApplyReadReceipt(ReadReceipt receipt)
        {
            var conversation = GroupsList.SelectedItem as ChatGroup;
            if (receipt == null || conversation == null || !conversation.IsDirect || receipt.UserId != conversation.DirectUserId) return;
            if (!string.IsNullOrEmpty(receipt.ConversationId) && receipt.ConversationId != JsonReader.DirectConversationId(currentUserId, conversation.DirectUserId)) return;
            var target = messages.LastOrDefault(item => item.IsMine && ChatMessage.CompareIds(item.Id, receipt.MessageId) <= 0);
            if (target == null || target == seenMessage) return;
            if (seenMessage != null && messages.Contains(seenMessage) && ChatMessage.CompareIds(seenMessage.Id, target.Id) > 0) return;
            if (seenMessage != null) seenMessage.ReceiptText = null;
            seenMessage = target;
            target.ReceiptText = "Seen";
        }

        // Applies edits, deletions and like changes to a message already on screen.
        private void UpdateMessage(ChatMessage updated)
        {
            var existing = messages.FirstOrDefault(item => item.Id == updated.Id);
            if (existing == null) return;
            updated.ApplyCurrentUser(currentUserId);
            if (existing.Text == updated.Text && existing.ImageUrl == updated.ImageUrl && existing.VideoUrl == updated.VideoUrl && existing.IsEdited == updated.IsEdited)
            {
                if (!existing.FavoritedBy.OrderBy(id => id).SequenceEqual(updated.FavoritedBy.OrderBy(id => id))) existing.SetLikes(updated.FavoritedBy, currentUserId);
                return;
            }
            if (updated.FavoritedBy.Count == 0 && existing.FavoritedBy.Count > 0) updated.SetLikes(existing.FavoritedBy.ToList(), currentUserId);
            updated.ReceiptText = existing.ReceiptText;
            if (updated.FileId == existing.FileId) updated.FileInfo = existing.FileInfo;
            if (seenMessage == existing) seenMessage = updated;
            messages[messages.IndexOf(existing)] = updated;
        }

        private async void Push_Connected(object sender, EventArgs e)
        {
            // Catch up on anything sent while live updates were disconnected.
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () => await RefreshOpenConversationAsync());
        }

        // Invitations and other account events arrive as types we don't parse, so re-read the chat list instead.
        private void Push_OtherUserEvent(object sender, string type)
        {
            ScheduleChatListRefresh();
        }

        private async void ScheduleChatListRefresh()
        {
            if (mergeRefreshPending) return;
            mergeRefreshPending = true;
            await Task.Delay(TimeSpan.FromSeconds(2));
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                mergeRefreshPending = false;
                if (api == null) return;
                try
                {
                    await MergeConversationsAsync();
                    await RefreshOpenConversationAsync();
                    await RefreshJoinRequestsAsync(GroupsList.SelectedItem as ChatGroup);
                }
                catch (Exception exception)
                {
                    Diagnostics.Error("Chats could not be refreshed after a live update.", exception);
                }
            });
        }

        // Unlike LoadConversationsAsync, keeps the open chat in place: adds and updates entries, and drops groups the user is no longer in.
        private async Task MergeConversationsAsync()
        {
            var groupsTask = api.GetGroupsAsync();
            var chatsTask = api.GetChatsAsync();
            var loadedGroups = await groupsTask;
            var loaded = loadedGroups.Concat(await chatsTask).OrderBy(item => item.LastActivity).ToList();
            var added = 0;
            foreach (var conversation in loaded)
            {
                var existing = groups.FirstOrDefault(item => conversation.IsDirect
                    ? item.IsDirect && item.DirectUserId == conversation.DirectUserId
                    : !item.IsDirect && item.Id == conversation.Id);
                if (existing == null)
                {
                    if (conversation.IsDirect) AppSession.Remember(conversation.DirectUserId, conversation.Name, conversation.ImageUrl);
                    groups.Insert(0, conversation);
                    added++;
                    continue;
                }
                if (conversation.LastActivity <= existing.LastActivity) continue;
                existing.Preview = conversation.Preview;
                existing.LastActivity = conversation.LastActivity;
                existing.RequiresApproval = conversation.RequiresApproval;
                var index = groups.IndexOf(existing);
                if (index > 0 && existing != GroupsList.SelectedItem) groups.Move(index, 0);
            }
            // The group list is fetched in full, so a missing group was deleted or the user was removed from it.
            var gone = groups.Where(item => !item.IsDirect && !loadedGroups.Any(group => group.Id == item.Id)).ToList();
            foreach (var group in gone)
            {
                var wasOpen = GroupsList.SelectedItem == group;
                RemoveConversation(group);
                if (wasOpen) SetStatus(group.Name + " is no longer available. It was deleted or you were removed.");
            }
            if (added + gone.Count > 0) Diagnostics.Info("Chats refreshed; " + added + " new, " + gone.Count + " removed");
        }

        private async void App_Resuming(object sender, object e)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                if (api == null) return;
                try
                {
                    // Pickers suspend the app on phones, so keep the open chat selected rather than rebuilding the list.
                    await MergeConversationsAsync();
                    if (App.IsInForeground) BackgroundSync.MarkSeen(groups);
                }
                catch (Exception exception)
                {
                    Diagnostics.Error("Chats could not be refreshed.", exception);
                }
                await RefreshOpenConversationAsync();
                await RefreshJoinRequestsAsync(GroupsList.SelectedItem as ChatGroup);
            });
        }

        private void UpdateConversationPreview(ChatGroup conversation, ChatMessage message)
        {
            var isDirect = string.IsNullOrWhiteSpace(message.GroupId);
            conversation.Preview = (isDirect ? string.Empty : message.SenderName + ": ") + message.Text;
            conversation.LastActivity = DateTimeOffset.Now;
            var index = groups.IndexOf(conversation);
            if (index > 0 && conversation != GroupsList.SelectedItem) groups.Move(index, 0);
        }

        // Inserts in time order and ignores messages already shown, so sends, push and refreshes can overlap.
        private bool AddMessage(ChatMessage message)
        {
            if (string.IsNullOrEmpty(message.Id) || messages.Any(item => item.Id == message.Id)) return false;
            message.ApplyCurrentUser(currentUserId);
            var index = messages.Count;
            while (index > 0 && messages[index - 1].CreatedAt > message.CreatedAt) index--;
            messages.Insert(index, message);
            if (index == messages.Count - 1 && App.IsInForeground) BackgroundSync.MarkSeen(GroupsList.SelectedItem as ChatGroup, message.Id);
            return true;
        }

        private async Task RefreshOpenConversationAsync()
        {
            var conversation = GroupsList.SelectedItem as ChatGroup;
            if (conversation == null || api == null || refreshingConversation) return;
            refreshingConversation = true;
            try
            {
                var latest = conversation.IsDirect
                    ? await api.GetDirectMessagesAsync(conversation.DirectUserId)
                    : await api.GetMessagesAsync(conversation.Id);
                if (GroupsList.SelectedItem != conversation) return;
                ChatMessage newest = null;
                foreach (var message in latest.Reverse())
                {
                    if (AddMessage(message)) newest = message;
                    else UpdateMessage(message);
                }
                if (newest != null && messages.Count > 0 && messages[messages.Count - 1] == newest) MessagesList.ScrollIntoView(newest);
                if (newest != null) ResolveFileNames(conversation);
                ApplyReadReceipt((latest as DirectMessageList)?.ReadReceipt);
                if (newest != null && !newest.IsMine) SendReadReceipt(conversation);
            }
            catch (Exception exception)
            {
                Diagnostics.Info("Conversation refresh failed (" + exception.GetType().Name + ")");
            }
            finally
            {
                refreshingConversation = false;
            }
        }

        private List<KnownUser> directPeople = new List<KnownUser>();

        private async void NewDirectMessageButton_Click(object sender, RoutedEventArgs e)
        {
            DirectSearchBox.Text = string.Empty;
            directPeople = CollectDirectPeople();
            ShowDirectPeople();
            DirectMessagePane.Visibility = Visibility.Visible;

            // Groups are listed without their members, so fetch them the first time someone starts a direct message.
            var missing = groups.Where(item => !item.IsDirect && !item.MembersLoaded).ToList();
            if (missing.Count == 0) return;
            DirectMessageStatusText.Text = "Loading people from your groups...";
            await Task.WhenAll(missing.Select(LoadMembersAsync));
            if (DirectMessagePane.Visibility != Visibility.Visible) return;
            directPeople = CollectDirectPeople();
            ShowDirectPeople();
        }

        private List<KnownUser> CollectDirectPeople()
        {
            // GroupMe's API has no people search, so offer everyone from the user's groups.
            return groups.Where(item => !item.IsDirect)
                .SelectMany(group => group.Members.Select(member => new { group, member }))
                .Where(pair => !string.IsNullOrEmpty(pair.member.UserId) && pair.member.UserId != currentUserId)
                .GroupBy(pair => pair.member.UserId)
                .Select(shared => new KnownUser
                {
                    UserId = shared.Key,
                    Name = shared.First().member.Nickname,
                    ImageUrl = shared.Select(pair => pair.member.ImageUrl).FirstOrDefault(url => !string.IsNullOrWhiteSpace(url)),
                    Detail = shared.Count() == 1 ? shared.First().group.Name : "In " + shared.Count() + " of your groups"
                })
                .OrderBy(person => person.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private async Task LoadMembersAsync(ChatGroup group)
        {
            try
            {
                var details = await api.GetGroupAsync(group.Id);
                if (details == null) return;
                group.Members = details.Members;
                if (!string.IsNullOrEmpty(details.CreatorUserId)) group.CreatorUserId = details.CreatorUserId;
                group.MembersLoaded = true;
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Members of group " + group.Id + " could not be loaded.", exception);
            }
        }

        private void DirectSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ShowDirectPeople();
        }

        private void ShowDirectPeople()
        {
            var query = DirectSearchBox.Text.Trim();
            var matches = string.IsNullOrEmpty(query)
                ? directPeople
                : directPeople.Where(person => (person.Name ?? string.Empty).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            DirectPeopleList.ItemsSource = matches;
            DirectMessageStatusText.Text = directPeople.Count == 0
                ? "No one to show yet. Add people to a group by phone number or email, then message them from here."
                : matches.Count == 0 ? "No one in your groups matches \"" + query + "\"." : string.Empty;
        }

        private void DirectPeopleList_ItemClick(object sender, ItemClickEventArgs e)
        {
            var person = e.ClickedItem as KnownUser;
            if (person == null) return;
            DirectMessagePane.Visibility = Visibility.Collapsed;
            OpenDirectChat(person.UserId, person.Name, person.ImageUrl);
        }

        private void SenderAvatar_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            var message = (sender as FrameworkElement)?.DataContext as ChatMessage;
            if (message == null || message.IsSystem || message.IsMine || string.IsNullOrEmpty(message.SenderId) || message.SenderId == currentUserId) return;
            if (message.SenderId == "system" || message.SenderId == "calendar") return;
            e.Handled = true;
            var selected = GroupsList.SelectedItem as ChatGroup;
            if (selected == null || selected.IsDirect) return;
            var member = selected.Members.FirstOrDefault(item => item.UserId == message.SenderId);
            OpenDirectChat(message.SenderId, member?.Nickname ?? message.SenderName, member?.ImageUrl);
        }

        private void OpenDirectChat(string userId, string name, string imageUrl)
        {
            var conversation = groups.FirstOrDefault(item => item.DirectUserId == userId);
            if (conversation == null)
            {
                conversation = new ChatGroup
                {
                    Id = "direct:" + userId,
                    DirectUserId = userId,
                    Name = name,
                    ImageUrl = imageUrl,
                    Description = "Direct message"
                };
                groups.Insert(0, conversation);
                AppSession.Remember(userId, name, imageUrl);
            }
            GroupsList.SelectedItem = conversation;
        }

        private readonly ObservableCollection<JoinRequest> joinRequests = new ObservableCollection<JoinRequest>();

        private void UpdateMessageRequestPanel(ChatGroup group)
        {
            var isRequest = group != null && group.IsDirect && group.RequiresApproval;
            MessageRequestPanel.Visibility = isRequest ? Visibility.Visible : Visibility.Collapsed;
            ComposerGrid.Visibility = isRequest ? Visibility.Collapsed : Visibility.Visible;
            if (isRequest) MessageRequestTitle.Text = group.Name + " wants to send you a message";
            AcceptRequestButton.IsEnabled = DeleteRequestButton.IsEnabled = BlockRequestButton.IsEnabled = true;
        }

        private async void AcceptRequestButton_Click(object sender, RoutedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null || !group.IsDirect || api == null) return;
            AcceptRequestButton.IsEnabled = DeleteRequestButton.IsEnabled = BlockRequestButton.IsEnabled = false;
            try
            {
                await api.ApproveChatAsync(group.DirectUserId);
                Diagnostics.Info("Accepted message request from " + group.DirectUserId);
                group.RequiresApproval = false;
                SetStatus(string.Empty);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Message request could not be accepted.", exception);
                SetStatus("The request could not be accepted. " + (exception is GroupMeApiException ? exception.Message : string.Empty));
            }
            if (GroupsList.SelectedItem == group) UpdateMessageRequestPanel(group);
        }

        private async void DeleteRequestButton_Click(object sender, RoutedEventArgs e)
        {
            await RemoveMessageRequestAsync(false);
        }

        private async void BlockRequestButton_Click(object sender, RoutedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null) return;
            if (await ConfirmAsync("Block " + group.Name + "?", group.Name + " won't be able to message you or add you to groups.", "block")) await RemoveMessageRequestAsync(true);
        }

        private async Task RemoveMessageRequestAsync(bool block)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null || !group.IsDirect || api == null) return;
            AcceptRequestButton.IsEnabled = DeleteRequestButton.IsEnabled = BlockRequestButton.IsEnabled = false;
            try
            {
                if (block) await api.BlockUserAsync(group.DirectUserId);
                await api.DeleteChatAsync(group.DirectUserId);
                Diagnostics.Info((block ? "Blocked and deleted" : "Deleted") + " message request from " + group.DirectUserId);
                RemoveConversation(group);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Message request could not be " + (block ? "blocked." : "deleted."), exception);
                SetStatus("The request could not be " + (block ? "blocked. " : "deleted. ") + (exception is GroupMeApiException ? exception.Message : string.Empty));
                AcceptRequestButton.IsEnabled = DeleteRequestButton.IsEnabled = BlockRequestButton.IsEnabled = true;
            }
        }

        private void RemoveConversation(ChatGroup conversation)
        {
            LiveTile.ClearUnread(conversation.Id);
            if (GroupsList.SelectedItem != conversation)
            {
                groups.Remove(conversation);
                return;
            }
            conversationRefreshTimer.Stop();
            GroupsList.SelectedItem = null;
            groups.Remove(conversation);
            messages.Clear();
            joinRequests.Clear();
            HideTyping();
            JoinRequestsBanner.Visibility = Visibility.Collapsed;
            MessageRequestPanel.Visibility = Visibility.Collapsed;
            ComposerGrid.Visibility = Visibility.Visible;
            ConversationTitle.Text = "Select a chat";
            AddGroupMemberButton.Visibility = Visibility.Collapsed;
            GroupMoreButton.Visibility = Visibility.Collapsed;
            ConversationInitials.Text = string.Empty;
            ConversationAvatar.ImageSource = null;
            EmptyConversationText.Visibility = Visibility.Visible;
            MembersPane.Visibility = Visibility.Collapsed;
            SetStatus(string.Empty);
            ShowChatList();
        }

        // GroupMe doesn't let the owner leave their own group, so they get Delete instead.
        private void UpdateGroupMenu(ChatGroup group)
        {
            var isOwner = !group.IsDirect && (group.CreatorUserId == currentUserId
                || group.Members.Exists(member => member.UserId == currentUserId && member.Roles.Contains("owner")));
            LeaveGroupItem.Visibility = isOwner ? Visibility.Collapsed : Visibility.Visible;
            DeleteGroupItem.Visibility = isOwner ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void LeaveGroupItem_Click(object sender, RoutedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null || group.IsDirect || api == null) return;
            if (!await ConfirmAsync("Leave " + group.Name + "?", "You'll stop getting its messages. Someone in the group will need to add you back if you want to return.", "leave")) return;
            try
            {
                if (!group.MembersLoaded) await LoadMembersAsync(group);
                var membership = group.Members.FirstOrDefault(member => member.UserId == currentUserId);
                if (membership == null || string.IsNullOrEmpty(membership.Id))
                {
                    SetStatus("Group10 couldn't find your membership in this group. Try again in a moment.");
                    return;
                }
                await api.LeaveGroupAsync(group.Id, membership.Id);
                Diagnostics.Info("Left group " + group.Id);
                RemoveConversation(group);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Group " + group.Id + " could not be left.", exception);
                SetStatus("You couldn't leave the group. " + (exception is GroupMeApiException ? exception.Message : string.Empty));
            }
        }

        private async void DeleteGroupItem_Click(object sender, RoutedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null || group.IsDirect || api == null) return;
            if (!await ConfirmAsync("Delete " + group.Name + "?", "The group and its messages will be deleted for everyone. This can't be undone.", "delete")) return;
            try
            {
                await api.DestroyGroupAsync(group.Id);
                Diagnostics.Info("Deleted group " + group.Id);
                RemoveConversation(group);
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Group " + group.Id + " could not be deleted.", exception);
                SetStatus("The group couldn't be deleted. " + (exception is GroupMeApiException ? exception.Message : string.Empty));
            }
        }

        private static async Task<bool> ConfirmAsync(string title, string content, string action)
        {
            var dialog = new Windows.UI.Popups.MessageDialog(content, title);
            dialog.Commands.Add(new Windows.UI.Popups.UICommand(action) { Id = true });
            dialog.Commands.Add(new Windows.UI.Popups.UICommand("cancel") { Id = false });
            dialog.DefaultCommandIndex = 1;
            dialog.CancelCommandIndex = 1;
            var choice = await dialog.ShowAsync();
            return choice != null && (bool)choice.Id;
        }

        private async void JoinInviteButton_Click(object sender, RoutedEventArgs e)
        {
            await RespondToInviteAsync(sender, true);
        }

        private async void DeclineInviteButton_Click(object sender, RoutedEventArgs e)
        {
            await RespondToInviteAsync(sender, false);
        }

        private async Task RespondToInviteAsync(object sender, bool join)
        {
            var button = sender as Button;
            var invite = button?.Tag as ChatMessage;
            var conversation = GroupsList.SelectedItem as ChatGroup;
            if (invite == null || conversation == null || api == null) return;
            button.IsEnabled = false;
            try
            {
                var conversationId = conversation.IsDirect ? JsonReader.DirectConversationId(currentUserId, conversation.DirectUserId) : conversation.Id;
                await api.RespondToGroupInviteAsync(invite, conversationId, join);
                Diagnostics.Info((join ? "Joined" : "Declined") + " group invite " + invite.InviteId + " for group " + invite.InviteGroupId);
                invite.InviteState = join ? "joined" : "declined";
                SetStatus(join ? "You joined " + invite.InviteGroupName + "." : string.Empty);
                if (join && !string.IsNullOrEmpty(invite.InviteGroupId) && !groups.Any(item => item.Id == invite.InviteGroupId))
                {
                    var joined = await api.GetGroupAsync(invite.InviteGroupId);
                    if (joined != null && !string.IsNullOrEmpty(joined.Id))
                    {
                        joined.MembersLoaded = true;
                        groups.Insert(0, joined);
                    }
                }
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Group invite could not be " + (join ? "accepted." : "declined."), exception);
                SetStatus("The invitation could not be " + (join ? "accepted. " : "declined. ") + (exception is GroupMeApiException ? exception.Message : string.Empty));
                button.IsEnabled = true;
            }
        }

        private async Task LoadGroupDetailsAsync(ChatGroup group)
        {
            if (!group.MembersLoaded) await LoadMembersAsync(group);
            if (GroupsList.SelectedItem == group) UpdateGroupMenu(group);
            if (!group.IsManagedBy(currentUserId) || GroupsList.SelectedItem != group) return;
            await RefreshJoinRequestsAsync(group);
        }

        // Requests to join arrive without a live event, so this also runs with the periodic chat list check.
        private async Task RefreshJoinRequestsAsync(ChatGroup group)
        {
            if (group == null || group.IsDirect || !group.IsManagedBy(currentUserId)) return;
            try
            {
                var pending = await api.GetJoinRequestsAsync(group.Id);
                if (GroupsList.SelectedItem != group) return;
                if (pending.Count != joinRequests.Count) Diagnostics.Info(pending.Count + " join requests for group " + group.Id);
                joinRequests.Clear();
                foreach (var request in pending) joinRequests.Add(request);
                UpdateJoinRequestsBanner();
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Join requests for group " + group.Id + " could not be loaded.", exception);
            }
        }

        private void UpdateJoinRequestsBanner()
        {
            JoinRequestsBanner.Visibility = joinRequests.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            JoinRequestsBannerText.Text = joinRequests.Count == 1
                ? joinRequests[0].Name + " wants to join this group."
                : joinRequests.Count + " people want to join this group.";
            if (joinRequests.Count == 0 && JoinRequestsPane.Visibility == Visibility.Visible) JoinRequestsStatusText.Text = "No more requests.";
        }

        private void ReviewJoinRequestsButton_Click(object sender, RoutedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null) return;
            JoinRequestsTitle.Text = "Join requests for " + group.Name;
            JoinRequestsList.ItemsSource = joinRequests;
            JoinRequestsStatusText.Text = string.Empty;
            JoinRequestsPane.Visibility = Visibility.Visible;
        }

        private void CloseJoinRequestsButton_Click(object sender, RoutedEventArgs e)
        {
            JoinRequestsPane.Visibility = Visibility.Collapsed;
        }

        private async void MembersItem_Click(object sender, RoutedEventArgs e)
        {
            var group = GroupsList.SelectedItem as ChatGroup;
            if (group == null || group.IsDirect || api == null) return;
            MembersTitle.Text = "Members";
            MembersList.ItemsSource = null;
            MembersStatusText.Text = "Loading members...";
            MembersPane.Visibility = Visibility.Visible;
            await LoadMembersAsync(group);
            if (MembersPane.Visibility != Visibility.Visible || GroupsList.SelectedItem != group) return;
            ShowMembers(group);
        }

        private void ShowMembers(ChatGroup group)
        {
            var canManage = group.IsManagedBy(currentUserId);
            var rows = group.Members
                .OrderBy(member => IsOwner(group, member) ? 0 : member.IsAdmin ? 1 : 2)
                .ThenBy(member => member.Nickname ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .Select(member =>
                {
                    var isMe = member.UserId == currentUserId;
                    var isOwner = IsOwner(group, member);
                    var labels = new List<string>();
                    if (isMe) labels.Add("You");
                    if (isOwner) labels.Add("Owner");
                    else if (member.IsAdmin) labels.Add("Admin");
                    return new MemberRow
                    {
                        Member = member,
                        Detail = string.Join(" · ", labels),
                        MessageVisibility = isMe || string.IsNullOrEmpty(member.UserId) ? Visibility.Collapsed : Visibility.Visible,
                        RemoveVisibility = canManage && !isMe && !isOwner ? Visibility.Visible : Visibility.Collapsed
                    };
                })
                .ToList();
            MembersTitle.Text = "Members (" + rows.Count + ")";
            MembersList.ItemsSource = rows;
            MembersStatusText.Text = rows.Count == 0 ? "Members couldn't be loaded. Check your connection and try again." : string.Empty;
        }

        private static bool IsOwner(ChatGroup group, GroupMember member)
        {
            return member.Roles.Contains("owner") || (!string.IsNullOrEmpty(group.CreatorUserId) && member.UserId == group.CreatorUserId);
        }

        private void CloseMembersButton_Click(object sender, RoutedEventArgs e)
        {
            MembersPane.Visibility = Visibility.Collapsed;
        }

        private void MessageMemberButton_Click(object sender, RoutedEventArgs e)
        {
            var row = (sender as Button)?.Tag as MemberRow;
            if (row == null) return;
            MembersPane.Visibility = Visibility.Collapsed;
            OpenDirectChat(row.Member.UserId, row.Member.Nickname, row.Member.ImageUrl);
        }

        private async void RemoveMemberButton_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var row = button?.Tag as MemberRow;
            var group = GroupsList.SelectedItem as ChatGroup;
            if (row == null || group == null || api == null) return;
            if (!await ConfirmAsync("Remove " + row.Name + "?", row.Name + " will be removed from " + group.Name + ".", "Remove")) return;
            button.IsEnabled = false;
            try
            {
                await api.RemoveMemberAsync(group.Id, row.Member.Id);
                Diagnostics.Info("Removed member " + row.Member.Id + " from group " + group.Id);
                group.Members.Remove(row.Member);
                if (MembersPane.Visibility == Visibility.Visible && GroupsList.SelectedItem == group)
                {
                    ShowMembers(group);
                    MembersStatusText.Text = "Removed " + row.Name + ".";
                }
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Member " + row.Member.Id + " could not be removed from group " + group.Id + ".", exception);
                SetStatus("Couldn't remove " + row.Name + ". " + (exception is GroupMeApiException ? exception.Message : string.Empty));
                button.IsEnabled = true;
            }
        }

        private async void ApproveJoinRequestButton_Click(object sender, RoutedEventArgs e)
        {
            await RespondToJoinRequestAsync(sender, true);
        }

        private async void DenyJoinRequestButton_Click(object sender, RoutedEventArgs e)
        {
            await RespondToJoinRequestAsync(sender, false);
        }

        private async Task RespondToJoinRequestAsync(object sender, bool approve)
        {
            var button = sender as Button;
            var request = button?.Tag as JoinRequest;
            var group = GroupsList.SelectedItem as ChatGroup;
            if (request == null || group == null || api == null) return;
            button.IsEnabled = false;
            try
            {
                await api.RespondToJoinRequestAsync(group.Id, request.MembershipId, approve);
                Diagnostics.Info((approve ? "Approved" : "Denied") + " join request " + request.MembershipId + " for group " + group.Id);
                joinRequests.Remove(request);
                if (approve) group.MembersLoaded = false;
                UpdateJoinRequestsBanner();
                if (joinRequests.Count > 0) SetStatus((approve ? "Approved " : "Denied ") + request.Name + ".");
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Join request could not be " + (approve ? "approved." : "denied."), exception);
                SetStatus("The request could not be " + (approve ? "approved. " : "denied. ") + (exception is GroupMeApiException ? exception.Message : string.Empty));
                button.IsEnabled = true;
            }
        }

        private void NewGroupButton_Click(object sender, RoutedEventArgs e)
        {
            GroupNameBox.Text = string.Empty;
            GroupDescriptionBox.Text = string.Empty;
            GroupShareToggle.IsOn = false;
            CreateGroupStatusText.Text = string.Empty;
            CreateGroupPane.Visibility = Visibility.Visible;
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

        private static string DescribeRedirect(string responseData)
        {
            Uri callback;
            if (string.IsNullOrEmpty(responseData)) return "none";
            if (!Uri.TryCreate(responseData, UriKind.Absolute, out callback)) return "unparsed";
            return callback.Scheme + "://" + callback.Host + callback.AbsolutePath + (responseData.Contains("access_token=") ? " (token)" : " (no token)");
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
            else if (AddPeoplePane.Visibility == Visibility.Visible)
            {
                AddPeopleStatusText.Text = message;
            }
            else if (DirectMessagePane.Visibility == Visibility.Visible)
            {
                DirectMessageStatusText.Text = message;
            }
            else if (JoinRequestsPane.Visibility == Visibility.Visible)
            {
                JoinRequestsStatusText.Text = message;
            }
            else if (MembersPane.Visibility == Visibility.Visible)
            {
                MembersStatusText.Text = message;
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
