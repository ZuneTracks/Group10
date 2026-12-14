using System;
using System.Globalization;
using Windows.Data.Json;

namespace Group10
{
    // GroupMe returns JSON null for many optional fields (for example "text" on photo-only
    // messages), and Windows.Data.Json's default-value overloads throw on null values.
    internal static class JsonReader
    {
        public static string ReadString(this JsonObject value, string name, string fallback = null)
        {
            IJsonValue item;
            if (value == null || !value.TryGetValue(name, out item)) return fallback;
            switch (item.ValueType)
            {
                case JsonValueType.String: return item.GetString();
                case JsonValueType.Number: return item.GetNumber().ToString("R", CultureInfo.InvariantCulture);
                case JsonValueType.Boolean: return item.GetBoolean() ? "true" : "false";
                default: return fallback;
            }
        }

        public static double ReadNumber(this JsonObject value, string name, double fallback = 0)
        {
            IJsonValue item;
            if (value == null || !value.TryGetValue(name, out item)) return fallback;
            if (item.ValueType == JsonValueType.Number) return item.GetNumber();
            double parsed;
            if (item.ValueType == JsonValueType.String && double.TryParse(item.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) return parsed;
            return fallback;
        }

        public static JsonObject ReadObject(this JsonObject value, string name)
        {
            IJsonValue item;
            if (value == null || !value.TryGetValue(name, out item) || item.ValueType != JsonValueType.Object) return null;
            return item.GetObject();
        }

        public static JsonArray ReadArray(this JsonObject value, string name)
        {
            IJsonValue item;
            if (value == null || !value.TryGetValue(name, out item) || item.ValueType != JsonValueType.Array) return new JsonArray();
            return item.GetArray();
        }

        public static ChatMessage ReadMessage(JsonObject value)
        {
            var groupId = value.ReadString("group_id", string.Empty);
            var message = new ChatMessage
            {
                Id = value.ReadString("id", string.Empty),
                GroupId = groupId,
                SenderId = value.ReadString("user_id", value.ReadString("sender_id", string.Empty)),
                RecipientId = value.ReadString("recipient_id", string.Empty),
                SenderName = value.ReadString("name", "Unknown"),
                AvatarUrl = value.ReadString("avatar_url"),
                Text = value.ReadString("text", string.Empty),
                IsSystem = value.ReadString("system") == "true",
                CreatedAt = DateTimeOffset.FromUnixTimeSeconds((long)value.ReadNumber("created_at"))
            };

            foreach (var item in value.ReadArray("attachments"))
            {
                if (item.ValueType != JsonValueType.Object) continue;
                var attachment = item.GetObject();
                switch (attachment.ReadString("type", string.Empty))
                {
                    case "image":
                        if (message.ImageUrl == null) message.ImageUrl = attachment.ReadString("url");
                        break;
                    case "video":
                        if (message.VideoUrl == null)
                        {
                            message.VideoUrl = attachment.ReadString("url");
                            message.VideoPreviewUrl = attachment.ReadString("preview_url");
                        }
                        break;
                    case "location":
                        message.LocationName = attachment.ReadString("name");
                        if (attachment.ReadString("lat") != null && attachment.ReadString("lng") != null)
                        {
                            message.Latitude = attachment.ReadNumber("lat");
                            message.Longitude = attachment.ReadNumber("lng");
                        }
                        break;
                    case "file":
                        if (message.FileId == null) message.FileId = attachment.ReadString("file_id");
                        break;
                    case "group_invite":
                        message.InviteId = attachment.ReadString("invite_id");
                        message.InviteVersion = attachment.ReadString("invite_version");
                        message.InviteGroupId = attachment.ReadString("group_id");
                        message.InviteGroupName = attachment.ReadString("group_name", "a group");
                        message.InviteState = attachment.ReadString("state", "invited");
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(message.Text) && message.ImageUrl == null && message.VideoUrl == null && message.FileId == null && !message.Latitude.HasValue && message.InviteId == null)
            {
                message.Text = DescribeAttachments(value.ReadArray("attachments"));
            }

            foreach (var item in value.ReadArray("favorited_by"))
            {
                if (item.ValueType == JsonValueType.String) message.FavoritedBy.Add(item.GetString());
                else if (item.ValueType == JsonValueType.Number) message.FavoritedBy.Add(item.GetNumber().ToString("R", CultureInfo.InvariantCulture));
            }
            message.LikeCount = message.FavoritedBy.Count;
            message.IsEdited = value.ReadNumber("updated_at") > 0 && value.ReadString("deleted_at") == null;

            message.ConversationId = !string.IsNullOrEmpty(groupId)
                ? groupId
                : value.ReadString("conversation_id") ?? value.ReadString("chat_id") ?? DirectConversationId(message.SenderId, message.RecipientId);
            return message;
        }

        public static ReadReceipt ReadReadReceipt(JsonObject value)
        {
            var messageId = value.ReadString("message_id");
            var userId = value.ReadString("user_id");
            if (string.IsNullOrEmpty(messageId) || string.IsNullOrEmpty(userId)) return null;
            return new ReadReceipt { ConversationId = value.ReadString("chat_id", string.Empty), MessageId = messageId, UserId = userId };
        }

        // Direct message conversation ids are both user ids joined by "+", lowest first.
        public static string DirectConversationId(string firstUserId, string secondUserId)
        {
            long first, second;
            if (long.TryParse(firstUserId, out first) && long.TryParse(secondUserId, out second) && second < first)
            {
                return secondUserId + "+" + firstUserId;
            }
            return firstUserId + "+" + secondUserId;
        }

        public static ChatGroup ReadGroup(JsonObject value)
        {
            var group = new ChatGroup
            {
                Id = value.ReadString("id", string.Empty),
                Name = value.ReadString("name", "Untitled group"),
                Description = value.ReadString("description", string.Empty),
                ImageUrl = value.ReadString("image_url"),
                CreatorUserId = value.ReadString("creator_user_id", string.Empty),
                ShareUrl = value.ReadString("share_url")
            };
            foreach (var item in value.ReadArray("members"))
            {
                if (item.ValueType == JsonValueType.Object) group.Members.Add(ReadMember(item.GetObject()));
            }

            var messages = value.ReadObject("messages");
            var preview = messages.ReadObject("preview");
            group.LastActivity = DateTimeOffset.FromUnixTimeSeconds((long)messages.ReadNumber("last_message_created_at", value.ReadNumber("updated_at")));
            group.LastMessageId = messages.ReadString("last_message_id");
            if (preview != null) group.Preview = DescribePreview(preview.ReadString("nickname"), preview.ReadString("text"), preview.ReadArray("attachments"));
            return group;
        }

        public static ChatGroup ReadChat(JsonObject value)
        {
            var otherUser = value.ReadObject("other_user");
            var lastMessage = value.ReadObject("last_message");
            var otherUserId = otherUser.ReadString("id", string.Empty);
            var chat = new ChatGroup
            {
                Id = "direct:" + otherUserId,
                DirectUserId = otherUserId,
                Name = otherUser.ReadString("name", "GroupMe user"),
                Description = "Direct message",
                ImageUrl = otherUser.ReadString("avatar_url"),
                LastActivity = DateTimeOffset.FromUnixTimeSeconds((long)value.ReadNumber("updated_at")),
                RequiresApproval = value.ReadString("requires_approval") == "true"
            };
            if (lastMessage != null)
            {
                chat.Preview = DescribePreview(null, lastMessage.ReadString("text"), lastMessage.ReadArray("attachments"));
                chat.LastMessageId = lastMessage.ReadString("id");
                chat.LastSenderId = lastMessage.ReadString("sender_id");
            }
            return chat;
        }

        public static GroupMember ReadMember(JsonObject value)
        {
            var member = new GroupMember
            {
                Id = value.ReadString("id", string.Empty),
                UserId = value.ReadString("user_id", string.Empty),
                Nickname = value.ReadString("nickname", "Member"),
                ImageUrl = value.ReadString("image_url"),
                Muted = value.ReadString("muted") == "true"
            };
            foreach (var role in value.ReadArray("roles"))
            {
                if (role.ValueType == JsonValueType.String) member.Roles.Add(role.GetString());
            }
            return member;
        }

        public static string DescribePreview(string senderName, string text, JsonArray attachments)
        {
            if (string.IsNullOrWhiteSpace(text)) text = DescribeAttachments(attachments);
            return string.IsNullOrWhiteSpace(senderName) ? text : senderName + ": " + text;
        }

        private static string DescribeAttachments(JsonArray attachments)
        {
            foreach (var item in attachments)
            {
                if (item.ValueType != JsonValueType.Object) continue;
                switch (item.GetObject().ReadString("type", string.Empty))
                {
                    case "image": return "[Photo]";
                    case "video": return "[Video]";
                    case "location": return "[Location]";
                    case "file": return "[File]";
                    case "emoji": return "[Emoji]";
                    case "group_invite": return "[Group invitation]";
                }
            }
            return attachments.Count > 0 ? "[Attachment]" : string.Empty;
        }

        public static JoinRequest ReadJoinRequest(JsonObject value)
        {
            return new JoinRequest
            {
                MembershipId = value.ReadString("id", string.Empty),
                UserId = value.ReadString("user_id", string.Empty),
                Name = value.ReadString("nickname", "GroupMe user"),
                ImageUrl = value.ReadString("image_url"),
                Answer = value.ReadObject("reason").ReadObject("answer").ReadString("response")
            };
        }
    }
}
