using System;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace Group10
{
    public sealed class ChatGroup
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string ImageUrl { get; set; }

        private BitmapImage avatar;

        // GroupMe's image service serves resized copies when a size suffix is appended.
        public ImageSource Avatar
        {
            get
            {
                Uri uri;
                if (avatar == null && !string.IsNullOrWhiteSpace(ImageUrl) && Uri.TryCreate(ImageUrl + ".preview", UriKind.Absolute, out uri))
                {
                    avatar = new BitmapImage(uri) { DecodePixelWidth = 96, DecodePixelType = DecodePixelType.Logical };
                }
                return avatar;
            }
        }
        public string DirectUserId { get; set; }
        public bool IsDirect { get { return !string.IsNullOrWhiteSpace(DirectUserId); } }
        public string Initials
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Name)) return "?";
                var parts = Name.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 1) return parts[0].Substring(0, 1).ToUpperInvariant();
                return (parts[0].Substring(0, 1) + parts[parts.Length - 1].Substring(0, 1)).ToUpperInvariant();
            }
        }
    }

    public sealed class ChatMessage
    {
        public string Id { get; set; }
        public string GroupId { get; set; }
        public string SenderId { get; set; }
        public string RecipientId { get; set; }
        public string SenderName { get; set; }
        public string Text { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public string Timestamp { get { return CreatedAt.LocalDateTime.ToString("g"); } }
        public string ShortTimestamp { get { return CreatedAt.LocalDateTime.ToString("h:mm tt"); } }
    }

    public sealed class GroupMeUser
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }
}
