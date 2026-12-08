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
            var text = value.ReadString("text");
            if (string.IsNullOrWhiteSpace(text)) text = DescribeAttachments(value.ReadArray("attachments"));
            return new ChatMessage
            {
                Id = value.ReadString("id", string.Empty),
                GroupId = value.ReadString("group_id", string.Empty),
                SenderId = value.ReadString("user_id", string.Empty),
                RecipientId = value.ReadString("recipient_id", string.Empty),
                SenderName = value.ReadString("name", "Unknown"),
                Text = text,
                CreatedAt = DateTimeOffset.FromUnixTimeSeconds((long)value.ReadNumber("created_at"))
            };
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
                }
            }
            return attachments.Count > 0 ? "[Attachment]" : string.Empty;
        }
    }
}
