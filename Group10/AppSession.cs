using System.Collections.Generic;

namespace Group10
{
    public enum PendingMainAction
    {
        None,
        SignOut,
        ShowDiagnostics,
        RefreshConversations
    }

    // Shared state for pages navigated from the main chat shell.
    public static class AppSession
    {
        private static readonly Dictionary<string, KnownUser> knownUsers = new Dictionary<string, KnownUser>();

        public static GroupMeApiClient Api { get; set; }
        public static GroupMeUser CurrentUser { get; set; }
        public static PendingMainAction PendingAction { get; set; }
        public static ChatGroup PendingConversation { get; set; }
        public static string PendingConversationId { get; set; }

        public static void Remember(string userId, string name, string imageUrl)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(name)) return;
            KnownUser existing;
            if (knownUsers.TryGetValue(userId, out existing) && string.IsNullOrWhiteSpace(imageUrl)) imageUrl = existing.ImageUrl;
            knownUsers[userId] = new KnownUser { UserId = userId, Name = name, ImageUrl = imageUrl };
        }

        public static KnownUser Lookup(string userId)
        {
            KnownUser user;
            if (userId != null && knownUsers.TryGetValue(userId, out user)) return user;
            return new KnownUser { UserId = userId, Name = "GroupMe user " + userId };
        }

        public static void Clear()
        {
            Api = null;
            CurrentUser = null;
            PendingAction = PendingMainAction.None;
            PendingConversation = null;
            PendingConversationId = null;
            knownUsers.Clear();
        }
    }
}
