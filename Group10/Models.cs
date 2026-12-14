using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Windows.UI;
using Windows.UI.Xaml;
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

        public static ImageSource Large(string imageUrl)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(imageUrl) || !Uri.TryCreate(imageUrl, UriKind.Absolute, out uri)) return null;
            return new BitmapImage(uri) { DecodePixelWidth = 480, DecodePixelType = DecodePixelType.Logical };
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
        private bool requiresApproval;

        public string Id { get; set; }
        public string DirectUserId { get; set; }
        public string CreatorUserId { get; set; }
        public string ShareUrl { get; set; }
        public string LastMessageId { get; set; }
        public string LastSenderId { get; set; }
        public List<GroupMember> Members { get; set; } = new List<GroupMember>();
        public bool MembersLoaded { get; set; }
        public bool IsDirect { get { return !string.IsNullOrWhiteSpace(DirectUserId); } }

        // Not part of the documented public API: a direct message from someone new waits for the recipient to accept it.
        public bool RequiresApproval
        {
            get { return requiresApproval; }
            set { if (SetProperty(ref requiresApproval, value)) OnPropertyChanged("RequestVisibility"); }
        }

        public Visibility RequestVisibility { get { return RequiresApproval ? Visibility.Visible : Visibility.Collapsed; } }

        public bool IsManagedBy(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return false;
            return CreatorUserId == userId || Members.Exists(member => member.UserId == userId && member.IsAdmin);
        }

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
        private int likeCount;
        private bool isLikedByMe;
        private ImageSource avatar;
        private ImageSource image;
        private string receiptText;
        private string inviteState;

        public ChatMessage()
        {
            FavoritedBy = new List<string>();
        }

        public string Id { get; set; }
        public string GroupId { get; set; }
        public string ConversationId { get; set; }
        public string SenderId { get; set; }
        public string RecipientId { get; set; }
        public string SenderName { get; set; }
        public string AvatarUrl { get; set; }
        public string Text { get; set; }
        public string ImageUrl { get; set; }
        public string VideoUrl { get; set; }
        public string VideoPreviewUrl { get; set; }
        public string LocationName { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public bool IsSystem { get; set; }
        public bool IsMine { get; set; }
        public List<string> FavoritedBy { get; private set; }
        public DateTimeOffset CreatedAt { get; set; }
        public string Timestamp { get { return CreatedAt.LocalDateTime.ToString("g"); } }
        public string ShortTimestamp
        {
            get
            {
                var local = CreatedAt.LocalDateTime;
                var text = local.Date == DateTime.Now.Date ? local.ToString("h:mm tt") : local.ToString("MMM d, h:mm tt");
                return IsEdited ? text + " \u00B7 Edited" : text;
            }
        }
        public bool IsEdited { get; set; }
        public string Initials { get { return ImageService.Initials(SenderName); } }

        // Not part of the documented public API: group invitations arrive as a direct message attachment.
        public string InviteId { get; set; }
        public string InviteVersion { get; set; }
        public string InviteGroupId { get; set; }
        public string InviteGroupName { get; set; }

        public string InviteState
        {
            get { return inviteState; }
            set
            {
                if (!SetProperty(ref inviteState, value)) return;
                OnPropertyChanged("InviteStatusText");
                OnPropertyChanged("InviteActionsVisibility");
            }
        }

        public Visibility InviteVisibility { get { return string.IsNullOrEmpty(InviteId) ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility InviteActionsVisibility
        {
            get { return !IsMine && InviteState == "invited" && !string.IsNullOrEmpty(InviteVersion) ? Visibility.Visible : Visibility.Collapsed; }
        }

        public string InviteStatusText
        {
            get
            {
                switch (InviteState)
                {
                    case "joined": return "Joined";
                    case "declined": return "Declined";
                    case "expired": return "This invitation has expired.";
                    case "removed": return "This invitation is no longer available.";
                    default: return IsMine ? "Invitation sent" : "You're invited to join this group.";
                }
            }
        }

        public ImageSource Avatar
        {
            get { return avatar ?? (avatar = ImageService.Thumbnail(AvatarUrl, 72)); }
        }

        public ImageSource Image
        {
            get { return image ?? (image = ImageService.Large(ImageUrl ?? VideoPreviewUrl)); }
        }

        public bool HasText { get { return !string.IsNullOrWhiteSpace(Text); } }
        public Visibility TextVisibility { get { return HasText ? Visibility.Visible : Visibility.Collapsed; } }
        public bool HasVideo { get { return !string.IsNullOrWhiteSpace(VideoUrl); } }
        public Visibility ImageVisibility { get { return string.IsNullOrWhiteSpace(ImageUrl) && !HasVideo ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility VideoVisibility { get { return HasVideo ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility LocationVisibility { get { return Latitude.HasValue && Longitude.HasValue ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility SenderVisibility { get { return IsSystem ? Visibility.Collapsed : Visibility.Visible; } }
        public string LocationText { get { return "\uD83D\uDCCD " + (string.IsNullOrWhiteSpace(LocationName) ? "Shared location" : LocationName); } }
        public HorizontalAlignment BubbleAlignment { get { return IsSystem ? HorizontalAlignment.Center : HorizontalAlignment.Left; } }
        public Visibility MyBubbleVisibility { get { return !IsSystem && IsMine ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility OtherBubbleVisibility { get { return !IsSystem && !IsMine ? Visibility.Visible : Visibility.Collapsed; } }

        public int LikeCount
        {
            get { return likeCount; }
            set { if (SetProperty(ref likeCount, value)) OnPropertyChanged("LikeText"); }
        }

        public bool IsLikedByMe
        {
            get { return isLikedByMe; }
            set { if (SetProperty(ref isLikedByMe, value)) OnPropertyChanged("LikeText"); }
        }

        public string LikeText
        {
            get { return (IsLikedByMe ? "\u2665" : "\u2661") + (LikeCount > 0 ? " " + LikeCount : string.Empty); }
        }

        public string ReceiptText
        {
            get { return receiptText; }
            set { if (SetProperty(ref receiptText, value)) OnPropertyChanged("ReceiptVisibility"); }
        }

        public Visibility ReceiptVisibility { get { return string.IsNullOrEmpty(ReceiptText) ? Visibility.Collapsed : Visibility.Visible; } }

        // Not part of the documented public API: shared files live on file.groupme.com and are looked up by id.
        public string FileId { get; set; }
        private SharedFileInfo fileInfo;

        public SharedFileInfo FileInfo
        {
            get { return fileInfo; }
            set { if (SetProperty(ref fileInfo, value)) OnPropertyChanged("FileText"); }
        }

        public Visibility FileVisibility { get { return string.IsNullOrEmpty(FileId) ? Visibility.Collapsed : Visibility.Visible; } }

        public string FileText
        {
            get
            {
                if (FileInfo == null || string.IsNullOrWhiteSpace(FileInfo.Name)) return "Shared file";
                return FileInfo.Size > 0 ? FileInfo.Name + " \u00B7 " + SharedFileInfo.FormatSize(FileInfo.Size) : FileInfo.Name;
            }
        }

        public void SetLikes(IEnumerable<string> userIds, string currentUserId)
        {
            FavoritedBy.Clear();
            FavoritedBy.AddRange(userIds);
            ApplyCurrentUser(currentUserId);
        }

        // GroupMe message ids are numeric strings that increase over time.
        public static int CompareIds(string first, string second)
        {
            first = first ?? string.Empty;
            second = second ?? string.Empty;
            return first.Length != second.Length ? first.Length.CompareTo(second.Length) : string.CompareOrdinal(first, second);
        }

        public void ApplyCurrentUser(string currentUserId)
        {
            IsMine = !string.IsNullOrEmpty(currentUserId) && SenderId == currentUserId;
            IsLikedByMe = !string.IsNullOrEmpty(currentUserId) && FavoritedBy.Contains(currentUserId);
            LikeCount = FavoritedBy.Count;
        }
    }

    // Read receipts are not part of the documented public API; GroupMe only shares them for direct messages.
    public sealed class ReadReceipt
    {
        public string ConversationId { get; set; }
        public string MessageId { get; set; }
        public string UserId { get; set; }
    }

    public sealed class DirectMessageList : List<ChatMessage>
    {
        public DirectMessageList(IEnumerable<ChatMessage> messages) : base(messages)
        {
        }

        public ReadReceipt ReadReceipt { get; set; }
    }

    public sealed class VideoUpload
    {
        public string Url { get; set; }
        public string PreviewUrl { get; set; }
    }

    public sealed class SharedFileInfo
    {
        public string Name { get; set; }
        public long Size { get; set; }
        public string ContentType { get; set; }

        public static string FormatSize(long bytes)
        {
            if (bytes >= 1024 * 1024) return (bytes / (1024.0 * 1024)).ToString("0.#") + " MB";
            if (bytes >= 1024) return (bytes / 1024.0).ToString("0") + " KB";
            return bytes + " bytes";
        }
    }

    public sealed class GroupMeUser
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ImageUrl { get; set; }
        public string PhoneNumber { get; set; }
        public string Email { get; set; }
        public bool SmsMode { get; set; }
        public string Initials { get { return ImageService.Initials(Name); } }
        public ImageSource Avatar { get { return ImageService.Thumbnail(ImageUrl, 128); } }
    }

    public sealed class KnownUser
    {
        public string UserId { get; set; }
        public string Name { get; set; }
        public string ImageUrl { get; set; }
        public string Detail { get; set; }
        public string Initials { get { return ImageService.Initials(Name); } }
        public ImageSource Avatar { get { return ImageService.Thumbnail(ImageUrl, 72); } }
    }

    // Not part of the documented public API: someone asking to join a group that requires approval.
    // One row in the Members pane; which actions show depends on the viewer's role.
    public sealed class MemberRow
    {
        public GroupMember Member { get; set; }
        public string Detail { get; set; }
        public Visibility MessageVisibility { get; set; }
        public Visibility RemoveVisibility { get; set; }
        public string Name { get { return Member.Nickname; } }
        public string Initials { get { return Member.Initials; } }
        public ImageSource Avatar { get { return Member.Avatar; } }
        public Visibility DetailVisibility { get { return string.IsNullOrEmpty(Detail) ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility ActionsVisibility { get { return MessageVisibility == Visibility.Visible || RemoveVisibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed; } }
    }

    public sealed class JoinRequest
    {
        public string MembershipId { get; set; }
        public string UserId { get; set; }
        public string Name { get; set; }
        public string ImageUrl { get; set; }
        public string Answer { get; set; }
        public string Detail { get { return string.IsNullOrWhiteSpace(Answer) ? "Wants to join" : "\u201C" + Answer.Trim() + "\u201D"; } }
        public string Initials { get { return ImageService.Initials(Name); } }
        public ImageSource Avatar { get { return ImageService.Thumbnail(ImageUrl, 72); } }
    }
}
