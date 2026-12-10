using System;
using System.Linq;
using Windows.Data.Xml.Dom;
using Windows.Storage;
using Windows.UI.Notifications;

namespace Group10
{
    /// <summary>
    /// Start tile showing the last message received, with a badge counting unread messages
    /// across chats. Counts are kept per chat so opening one chat only clears its share.
    /// </summary>
    public static class LiveTile
    {
        private const string UnreadContainer = "TileUnread";

        public static void ShowMessage(string conversationName, string body)
        {
            try
            {
                var xml = new XmlDocument();
                var tile = xml.CreateElement("tile");
                xml.AppendChild(tile);
                var visual = xml.CreateElement("visual");
                tile.AppendChild(visual);
                AddBinding(xml, visual, "TileMedium", "caption", conversationName, body, 3);
                AddBinding(xml, visual, "TileWide", "base", conversationName, body, 3);
                AddBinding(xml, visual, "TileLarge", "base", conversationName, body, 8);
                TileUpdateManager.CreateTileUpdaterForApplication().Update(new TileNotification(xml));
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Live tile could not be updated.", exception);
            }
        }

        public static void AddUnread(string conversationId, int count)
        {
            if (string.IsNullOrEmpty(conversationId) || count <= 0) return;
            var unread = Unread();
            object value;
            var current = unread.Values.TryGetValue(conversationId, out value) && value is int ? (int)value : 0;
            unread.Values[conversationId] = current + count;
            UpdateBadge();
        }

        public static void ClearUnread(string conversationId)
        {
            if (string.IsNullOrEmpty(conversationId)) return;
            if (Unread().Values.Remove(conversationId)) UpdateBadge();
        }

        public static void Clear()
        {
            ApplicationData.Current.LocalSettings.DeleteContainer(UnreadContainer);
            try
            {
                TileUpdateManager.CreateTileUpdaterForApplication().Clear();
                BadgeUpdateManager.CreateBadgeUpdaterForApplication().Clear();
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Live tile could not be cleared.", exception);
            }
        }

        private static void UpdateBadge()
        {
            try
            {
                var total = Unread().Values.Values.OfType<int>().Sum();
                var updater = BadgeUpdateManager.CreateBadgeUpdaterForApplication();
                if (total <= 0)
                {
                    updater.Clear();
                    return;
                }
                var xml = new XmlDocument();
                var badge = xml.CreateElement("badge");
                badge.SetAttribute("value", Math.Min(total, 99).ToString());
                xml.AppendChild(badge);
                updater.Update(new BadgeNotification(xml));
            }
            catch (Exception exception)
            {
                Diagnostics.Error("Tile badge could not be updated.", exception);
            }
        }

        private static void AddBinding(XmlDocument xml, IXmlNode visual, string template, string titleStyle, string title, string body, int maxLines)
        {
            var binding = xml.CreateElement("binding");
            binding.SetAttribute("template", template);
            visual.AppendChild(binding);

            var titleText = xml.CreateElement("text");
            titleText.SetAttribute("hint-style", titleStyle);
            titleText.InnerText = title ?? string.Empty;
            binding.AppendChild(titleText);

            var bodyText = xml.CreateElement("text");
            bodyText.SetAttribute("hint-style", "captionSubtle");
            bodyText.SetAttribute("hint-wrap", "true");
            bodyText.SetAttribute("hint-maxLines", maxLines.ToString());
            bodyText.InnerText = body ?? string.Empty;
            binding.AppendChild(bodyText);
        }

        private static ApplicationDataContainer Unread()
        {
            return ApplicationData.Current.LocalSettings.CreateContainer(UnreadContainer, ApplicationDataCreateDisposition.Always);
        }
    }
}
