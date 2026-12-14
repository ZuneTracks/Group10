using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Background;
using Windows.Data.Xml.Dom;
using Windows.Storage;
using Windows.UI.Notifications;

namespace Group10
{
    /// <summary>
    /// Periodic in-process check for new messages. GroupMe's public API has no Windows push
    /// notifications, so every 15 minutes Windows wakes the app in the background, the chat
    /// list is compared with the last message seen in each chat, and new messages from other
    /// people raise a toast.
    /// </summary>
    public static class BackgroundSync
    {
        public const string TaskName = "Group10BackgroundCheck";
        public const string LaunchPrefix = "conversation=";

        // Windows does not run time triggers more often than every 15 minutes.
        private const uint IntervalMinutes = 15;
        private const string EnabledKey = "BackgroundCheckEnabled";
        private const string UserIdKey = "BackgroundCheckUserId";
        private const string SeenContainer = "BackgroundCheckSeen";
        private const string ToastGroup = "messages";
        private const int MaxGroupsToInspect = 10;

        // Windows 10 Mobile gives a background activation about 30 seconds.
        private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(22);

        private static int running;

        public static bool IsEnabled
        {
            get
            {
                object value;
                return !(ApplicationData.Current.LocalSettings.Values.TryGetValue(EnabledKey, out value) && value is bool && !(bool)value);
            }
            set
            {
                ApplicationData.Current.LocalSettings.Values[EnabledKey] = value;
            }
        }

        public static async Task UpdateRegistrationAsync()
        {
            try
            {
                Unregister();
                if (!IsEnabled)
                {
                    Diagnostics.Info("Background check disabled");
                    return;
                }

                var access = await BackgroundExecutionManager.RequestAccessAsync();
                if (access == BackgroundAccessStatus.DeniedByUser || access == BackgroundAccessStatus.DeniedBySystemPolicy || access == BackgroundAccessStatus.Unspecified)
                {
                    Diagnostics.Info("Background check not allowed (" + access + ")");
                    return;
                }

                var builder = new BackgroundTaskBuilder { Name = TaskName };
                builder.SetTrigger(new TimeTrigger(IntervalMinutes, false));
                builder.AddCondition(new SystemCondition(SystemConditionType.InternetAvailable));
                builder.Register();
                Diagnostics.Info("Background check registered every " + IntervalMinutes + " minutes");
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Background check could not be registered.", exception);
            }
        }

        public static void Unregister()
        {
            foreach (var task in BackgroundTaskRegistration.AllTasks.Values.Where(item => item.Name == TaskName).ToList())
            {
                task.Unregister(false);
            }
        }

        public static void RememberUser(string userId)
        {
            ApplicationData.Current.LocalSettings.Values[UserIdKey] = userId;
        }

        public static void Reset()
        {
            Unregister();
            ApplicationData.Current.LocalSettings.Values.Remove(UserIdKey);
            ApplicationData.Current.LocalSettings.DeleteContainer(SeenContainer);
            ToastNotificationManager.History.Clear();
            LiveTile.Clear();
        }

        // Records what the user has already seen in the app so it isn't toasted later.
        public static void MarkSeen(IEnumerable<ChatGroup> conversations)
        {
            var seen = Seen();
            foreach (var conversation in conversations)
            {
                if (!string.IsNullOrEmpty(conversation.LastMessageId)) seen.Values[conversation.Id] = conversation.LastMessageId;
            }
        }

        public static void MarkSeen(ChatGroup conversation, string messageId)
        {
            if (conversation == null || string.IsNullOrEmpty(messageId)) return;
            conversation.LastMessageId = messageId;
            Seen().Values[conversation.Id] = messageId;
        }

        public static void ClearToasts(ChatGroup conversation)
        {
            LiveTile.ClearUnread(conversation.Id);
            try
            {
                ToastNotificationManager.History.Remove(conversation.Id, ToastGroup);
            }
            catch (Exception)
            {
                // Toast history is unavailable on some SKUs; nothing to clear.
            }
        }

        public static async Task RunAsync(IBackgroundTaskInstance taskInstance, bool appInForeground)
        {
            if (!IsEnabled || appInForeground) return;
            if (Interlocked.CompareExchange(ref running, 1, 0) != 0) return;

            var canceled = false;
            BackgroundTaskCanceledEventHandler onCanceled = (sender, reason) => canceled = true;
            var watch = Stopwatch.StartNew();
            var shown = 0;
            var checkedCount = 0;
            var changed = 0;
            var result = "done";
            try
            {
                taskInstance.Canceled += onCanceled;
                var token = new TokenStore().GetToken();
                if (string.IsNullOrWhiteSpace(token))
                {
                    result = "signed_out";
                    return;
                }

                var api = new GroupMeApiClient(token);
                object storedUserId;
                var userId = ApplicationData.Current.LocalSettings.Values.TryGetValue(UserIdKey, out storedUserId) ? storedUserId as string : null;
                if (string.IsNullOrEmpty(userId))
                {
                    userId = (await api.GetCurrentUserAsync()).Id;
                    RememberUser(userId);
                }

                var groupsTask = api.GetGroupsAsync();
                var chatsTask = api.GetChatsAsync();
                var conversations = (await groupsTask).Concat(await chatsTask).ToList();
                checkedCount = conversations.Count;
                var seen = Seen();
                var changedGroups = new List<KeyValuePair<ChatGroup, string>>();
                string tileTitle = null, tileBody = null;
                var tileTime = DateTimeOffset.MinValue;

                foreach (var conversation in conversations)
                {
                    if (string.IsNullOrEmpty(conversation.LastMessageId)) continue;
                    object previousValue;
                    var previous = seen.Values.TryGetValue(conversation.Id, out previousValue) ? previousValue as string : null;
                    seen.Values[conversation.Id] = conversation.LastMessageId;
                    if (previous == null || previous == conversation.LastMessageId) continue;
                    changed++;

                    if (conversation.IsDirect)
                    {
                        if (conversation.LastSenderId == userId) continue;
                        ShowToast(conversation, conversation.Name, conversation.Preview);
                        LiveTile.AddUnread(conversation.Id, 1);
                        if (conversation.LastActivity > tileTime)
                        {
                            tileTime = conversation.LastActivity;
                            tileTitle = conversation.Name;
                            tileBody = conversation.Preview;
                        }
                        shown++;
                    }
                    else
                    {
                        changedGroups.Add(new KeyValuePair<ChatGroup, string>(conversation, previous));
                    }
                }

                // Group previews don't say who sent the message, so read what arrived since the last check.
                foreach (var pair in changedGroups.OrderByDescending(item => item.Key.LastActivity).Take(MaxGroupsToInspect))
                {
                    if (canceled || watch.Elapsed > Deadline)
                    {
                        result = "deadline";
                        break;
                    }

                    var incoming = (await api.GetMessagesAfterAsync(pair.Key.Id, pair.Value))
                        .Where(message => message.SenderId != userId && !message.IsSystem)
                        .OrderBy(message => message.CreatedAt)
                        .ToList();
                    if (incoming.Count == 0) continue;
                    var latest = incoming[incoming.Count - 1];
                    var lastLine = latest.SenderName + ": " + (string.IsNullOrWhiteSpace(latest.Text) ? "Sent an attachment" : latest.Text);
                    var body = incoming.Count > 1 ? incoming.Count + " new messages. " + lastLine : lastLine;
                    ShowToast(pair.Key, pair.Key.Name, body);
                    LiveTile.AddUnread(pair.Key.Id, incoming.Count);
                    if (latest.CreatedAt > tileTime)
                    {
                        tileTime = latest.CreatedAt;
                        tileTitle = pair.Key.Name;
                        tileBody = lastLine;
                    }
                    shown++;
                }

                if (tileTitle != null)
                {
                    LiveTile.ShowMessage(tileTitle, tileBody);
                    Diagnostics.Info("Live tile updated from background check");
                }
            }
            catch (Exception exception)
            {
                result = "error";
                Diagnostics.Error("Background check failed.", exception);
            }
            finally
            {
                taskInstance.Canceled -= onCanceled;
                Volatile.Write(ref running, 0);
                Diagnostics.Info("Background check " + result + "; chats=" + checkedCount + "; changed=" + changed + "; toasts=" + shown + "; elapsed_ms=" + watch.ElapsedMilliseconds);
            }
        }

        private static ApplicationDataContainer Seen()
        {
            return ApplicationData.Current.LocalSettings.CreateContainer(SeenContainer, ApplicationDataCreateDisposition.Always);
        }

        // Used by live updates while the app is running but not on screen.
        public static void ShowMessageToast(ChatGroup conversation, string title, string body)
        {
            if (!IsEnabled || conversation == null) return;
            try
            {
                ShowToast(conversation, title, body);
                Diagnostics.Info("Live update toast shown");
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Live update toast failed.", exception);
            }
        }

        private static void ShowToast(ChatGroup conversation, string title, string body)
        {
            var xml = new XmlDocument();
            var toast = xml.CreateElement("toast");
            toast.SetAttribute("launch", LaunchPrefix + conversation.Id);
            xml.AppendChild(toast);
            var visual = xml.CreateElement("visual");
            toast.AppendChild(visual);
            var binding = xml.CreateElement("binding");
            binding.SetAttribute("template", "ToastGeneric");
            visual.AppendChild(binding);
            foreach (var line in new[] { title, body })
            {
                var text = xml.CreateElement("text");
                text.InnerText = line ?? string.Empty;
                binding.AppendChild(text);
            }

            var notification = new ToastNotification(xml) { Tag = conversation.Id, Group = ToastGroup };
            ToastNotificationManager.CreateToastNotifier().Show(notification);
        }
    }
}
