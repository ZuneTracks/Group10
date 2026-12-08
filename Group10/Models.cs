using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace Group10
{
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public static class ImageService
    {
        // GroupMe's image service serves resized copies when a size suffix is appended.
        public static ImageSource Thumbnail(string imageUrl, int decodeWidth = 96)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(imageUrl)) return null;
            var url = imageUrl.IndexOf("i.groupme.com", StringComparison.OrdinalIgnoreCase) >= 0 ? imageUrl + ".preview" : imageUrl;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return null;
            return new BitmapImage(uri) { DecodePixelWidth = decodeWidth, DecodePixelType = DecodePixelType.Logical };
        }

        public static string Initials(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "?";
            var parts = name.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1) return parts[0].Substring(0, 1).ToUpperInvariant();
            return (parts[0].Substring(0, 1) + parts[parts.Length - 1].Substring(0, 1)).ToUpperInvariant();
        }

        public static string RelativeTime(DateTimeOffset value)
        {
            if (value == DateTimeOffset.MinValue || value.ToUnixTimeSeconds() <= 0) return string.Empty;
            var local = value.LocalDateTime;
            var now = DateTime.Now;
            if (local.Date == now.Date) return local.ToString("h:mm tt");
            if (local.Date > now.Date.AddDays(-7)) return local.ToString("ddd");
            return local.Year == now.Year ? local.ToString("MMM d") : local.ToString("M/d/yy");
        }
    }

    public sealed class ChatGroup : ObservableObject
    {
        private string name;
        private string description;
        private string imageUrl;
        private string preview;
        private DateTimeOffset lastActivity;
        private ImageSource avatar;

        public string Id { get; set; }
        public string DirectUserId { get; set; }
        public string CreatorUserId { get; set; }
        public string ShareUrl { get; set; }
        public List<GroupMember> Members { get; set; } = new List<GroupMember>();
        public bool IsDirect { get { return !string.IsNullOrWhiteSpace(DirectUserId); } }

        public string Name
        {
            get { return name; }
            set { if (SetProperty(ref name, value)) OnPropertyChanged("Initials"); }
        }

        public string Description
        {
            get { return description; }
            set { SetProperty(ref description, value); }
        }

        public string ImageUrl
        {
            get { return imageUrl; }
            set { if (SetProperty(ref imageUrl, value)) { avatar = null; OnPropertyChanged("Avatar"); } }
        }

        public string Preview
        {
            get { return preview; }
            set { if (SetProperty(ref preview, value)) OnPropertyChanged("Subtitle"); }
        }

        public DateTimeOffset LastActivity
        {
            get { return lastActivity; }
            set { if (SetProperty(ref lastActivity, value)) OnPropertyChanged("LastActivityText"); }
        }

        public string Subtitle { get { return string.IsNullOrWhiteSpace(Preview) ? Description : Preview; } }
        public string LastActivityText { get { return ImageService.RelativeTime(LastActivity); } }
        public string Initials { get { return ImageService.Initials(Name); } }
        public ImageSource Avatar { get { return avatar ?? (avatar = ImageService.Thumbnail(ImageUrl)); } }
    }

    public sealed class GroupMember
    {
        private ImageSource avatar;

        public string Id { get; set; }
        public string UserId { get; set; }
        public string Nickname { get; set; }
        public string ImageUrl { get; set; }
        public bool Muted { get; set; }
        public List<string> Roles { get; set; } = new List<string>();
        public string Initials { get { return ImageService.Initials(Nickname); } }
        public ImageSource Avatar { get { return avatar ?? (avatar = ImageService.Thumbnail(ImageUrl)); } }
        public bool IsAdmin { get { return Roles.Contains("admin") || Roles.Contains("owner"); } }
    }

    public sealed class ChatMessage : ObservableObject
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
