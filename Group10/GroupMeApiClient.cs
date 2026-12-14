using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Windows.Data.Json;

namespace Group10
{
    public sealed class GroupMeApiException : Exception
    {
        public GroupMeApiException(HttpStatusCode statusCode, string message) : base(message)
        {
            StatusCode = statusCode;
        }

        public HttpStatusCode StatusCode { get; private set; }
    }

    public sealed class GroupMeApiClient
    {
        private const string BaseAddress = "https://api.groupme.com/v3/";
        private const string ImageServiceAddress = "https://image.groupme.com/pictures";
        // Not part of the documented public API; this is the service GroupMe's own apps use for videos.
        private const string VideoServiceAddress = "https://video.groupme.com/transcode";
        // Also undocumented: GroupMe's file-sharing service, keyed by group id or "userA+userB" for a direct chat.
        private const string FileServiceAddress = "https://file.groupme.com/v1/";
        public const long MaxFileBytes = 50L * 1024 * 1024;
        private const string ReadReceiptsAddress = "https://v2.groupme.com/read_receipts";
        private static readonly TimeSpan VideoProcessingTimeout = TimeSpan.FromMinutes(10);
        private const int PageSize = 100;
        private readonly HttpClient client = new HttpClient();
        private readonly HttpClient videoClient = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };

        public GroupMeApiClient(string accessToken)
        {
            client.DefaultRequestHeaders.Add("X-Access-Token", accessToken);
            videoClient.DefaultRequestHeaders.Add("X-Access-Token", accessToken);
        }

        public string CurrentUserId { get; private set; }

        public async Task<GroupMeUser> GetCurrentUserAsync()
        {
            var user = ReadUser((await GetAsync("users/me")).ReadObject("response"));
            CurrentUserId = user.Id;
            return user;
        }

        public async Task<GroupMeUser> UpdateCurrentUserAsync(string name, string email, string zipCode, string avatarUrl)
        {
            var body = new JsonObject();
            if (name != null) body["name"] = JsonValue.CreateStringValue(name);
            if (email != null) body["email"] = JsonValue.CreateStringValue(email);
            if (zipCode != null) body["zip_code"] = JsonValue.CreateStringValue(zipCode);
            if (avatarUrl != null) body["avatar_url"] = JsonValue.CreateStringValue(avatarUrl);
            return ReadUser((await PostAsync("users/update", body)).ReadObject("response"));
        }

        public Task EnableSmsModeAsync(int hours)
        {
            return PostAsync("users/sms_mode", new JsonObject { ["duration"] = JsonValue.CreateNumberValue(Math.Max(1, Math.Min(48, hours))) });
        }

        public Task DisableSmsModeAsync()
        {
            return PostAsync("users/sms_mode/delete", null);
        }

        public async Task<IReadOnlyList<string>> GetBlockedUserIdsAsync()
        {
            var response = await GetAsync("blocks?user=" + Uri.EscapeDataString(CurrentUserId));
            return response.ReadObject("response").ReadArray("blocks")
                .Where(item => item.ValueType == JsonValueType.Object)
                .Select(item => item.GetObject().ReadString("blocked_user_id"))
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToList();
        }

        public Task BlockUserAsync(string otherUserId)
        {
            return PostAsync("blocks?user=" + Uri.EscapeDataString(CurrentUserId) + "&otherUser=" + Uri.EscapeDataString(otherUserId), null);
        }

        public Task UnblockUserAsync(string otherUserId)
        {
            return PostAsync("blocks/delete?user=" + Uri.EscapeDataString(CurrentUserId) + "&otherUser=" + Uri.EscapeDataString(otherUserId), null);
        }

        private static GroupMeUser ReadUser(JsonObject user)
        {
            return new GroupMeUser
            {
                Id = user.ReadString("id"),
                Name = user.ReadString("name", "GroupMe user"),
                ImageUrl = user.ReadString("image_url"),
                PhoneNumber = user.ReadString("phone_number"),
                Email = user.ReadString("email"),
                SmsMode = user.ReadString("sms") == "true"
            };
        }

        public async Task<IReadOnlyList<ChatGroup>> GetGroupsAsync()
        {
            var groups = new List<ChatGroup>();
            for (var page = 1; ; page++)
            {
                var response = await GetAsync("groups?omit=memberships&per_page=" + PageSize + "&page=" + page);
                var items = response == null ? new JsonArray() : response.ReadArray("response");
                foreach (var item in items)
                {
                    if (item.ValueType == JsonValueType.Object) groups.Add(JsonReader.ReadGroup(item.GetObject()));
                }
                if (items.Count < PageSize) return groups;
            }
        }

        public async Task<IReadOnlyList<ChatGroup>> GetChatsAsync()
        {
            var chats = new List<ChatGroup>();
            for (var page = 1; page <= 10; page++)
            {
                var response = await GetAsync("chats?per_page=" + PageSize + "&page=" + page);
                var items = response == null ? new JsonArray() : response.ReadArray("response");
                foreach (var item in items)
                {
                    if (item.ValueType == JsonValueType.Object) chats.Add(JsonReader.ReadChat(item.GetObject()));
                }
                if (items.Count < PageSize) break;
            }
            return chats;
        }

        public async Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(string groupId, string beforeMessageId = null)
        {
            var path = "groups/" + Uri.EscapeDataString(groupId) + "/messages?limit=100";
            if (!string.IsNullOrWhiteSpace(beforeMessageId)) path += "&before_id=" + Uri.EscapeDataString(beforeMessageId);
            return ReadMessages((await GetAsync(path)).ReadObject("response"), "messages");
        }

        public async Task<IReadOnlyList<ChatMessage>> GetMessagesAfterAsync(string groupId, string afterMessageId)
        {
            var path = "groups/" + Uri.EscapeDataString(groupId) + "/messages?limit=20&after_id=" + Uri.EscapeDataString(afterMessageId);
            return ReadMessages((await GetAsync(path)).ReadObject("response"), "messages");
        }

        public async Task<DirectMessageList> GetDirectMessagesAsync(string otherUserId, string beforeMessageId = null)
        {
            var path = "direct_messages?other_user_id=" + Uri.EscapeDataString(otherUserId);
            if (!string.IsNullOrWhiteSpace(beforeMessageId)) path += "&before_id=" + Uri.EscapeDataString(beforeMessageId);
            var response = await GetAsync(path);
            var body = response.ReadObject("response") ?? response;
            return new DirectMessageList(ReadMessages(body, "direct_messages"))
            {
                ReadReceipt = JsonReader.ReadReadReceipt(body.ReadObject("read_receipt"))
            };
        }

        // Not part of the documented public API: tells the other person their direct messages were seen.
        public async Task MarkDirectMessagesReadAsync(string conversationId, string messageId)
        {
            try
            {
                await PostAsync("conversations/" + Uri.EscapeDataString(conversationId).Replace("%2B", "+") + "/read_receipt", null);
            }
            catch (GroupMeApiException)
            {
                var receipt = new JsonObject
                {
                    ["message_id"] = JsonValue.CreateStringValue(messageId),
                    ["chat_id"] = JsonValue.CreateStringValue(conversationId)
                };
                await PostAsync(ReadReceiptsAddress, new JsonObject { ["read_receipt"] = receipt });
            }
        }

        public async Task<ChatMessage> SendMessageAsync(string groupId, string text, string imageUrl = null, VideoUpload video = null, string fileId = null)
        {
            var message = new JsonObject
            {
                ["source_guid"] = JsonValue.CreateStringValue(Guid.NewGuid().ToString()),
                ["text"] = JsonValue.CreateStringValue(text ?? string.Empty),
                ["attachments"] = Attachments(imageUrl, video, fileId)
            };
            var payload = await PostAsync("groups/" + Uri.EscapeDataString(groupId) + "/messages", new JsonObject { ["message"] = message });
            return ReadSentMessage(payload, "message");
        }

        public async Task<ChatMessage> SendDirectMessageAsync(string recipientId, string text, string imageUrl = null, VideoUpload video = null, string fileId = null)
        {
            var directMessage = new JsonObject
            {
                ["source_guid"] = JsonValue.CreateStringValue(Guid.NewGuid().ToString()),
                ["recipient_id"] = JsonValue.CreateStringValue(recipientId),
                ["text"] = JsonValue.CreateStringValue(text ?? string.Empty),
                ["attachments"] = Attachments(imageUrl, video, fileId)
            };
            var payload = await PostAsync("direct_messages", new JsonObject { ["direct_message"] = directMessage });
            return ReadSentMessage(payload, "direct_message");
        }

        private static ChatMessage ReadSentMessage(JsonObject payload, string name)
        {
            var message = payload.ReadObject("response").ReadObject(name);
            return message == null ? null : JsonReader.ReadMessage(message);
        }

        public async Task<ChatGroup> CreateGroupAsync(string name, string description, bool createShareLink)
        {
            var body = new JsonObject
            {
                ["name"] = JsonValue.CreateStringValue(name),
                ["description"] = JsonValue.CreateStringValue(description),
                ["share"] = JsonValue.CreateBooleanValue(createShareLink)
            };
            var payload = await PostAsync("groups", body);
            return JsonReader.ReadGroup(payload.ReadObject("response") ?? new JsonObject());
        }

        // Joins through a group's share link. Returns null when the group requires approval and the
        // request is still waiting for an owner or admin.
        public async Task<ChatGroup> JoinGroupAsync(string groupId, string shareToken)
        {
            var payload = await PostAsync("groups/" + Uri.EscapeDataString(groupId) + "/join/" + Uri.EscapeDataString(shareToken), null);
            var group = payload?.ReadObject("response")?.ReadObject("group");
            if (group == null) return null;
            var joined = JsonReader.ReadGroup(group);
            return string.IsNullOrEmpty(joined.Id) ? null : joined;
        }

        public Task LikeMessageAsync(string conversationId, string messageId)
        {
            return PostAsync(LikePath(conversationId, messageId) + "/like", null);
        }

        public Task UnlikeMessageAsync(string conversationId, string messageId)
        {
            return PostAsync(LikePath(conversationId, messageId) + "/unlike", null);
        }

        // Direct message conversation ids are "userA+userB"; GroupMe returns 404 unless the "+" is sent literally.
        private static string LikePath(string conversationId, string messageId)
        {
            return "messages/" + Uri.EscapeDataString(conversationId).Replace("%2B", "+") + "/" + Uri.EscapeDataString(messageId);
        }

        // GroupMe identifies a new member by exactly one of user ID, phone number or email.
        // Adding is asynchronous: GroupMe returns a results_id, and only members listed in its results were added.
        // Returns true when added, false when GroupMe refused, and null when the result couldn't be confirmed.
        public async Task<bool?> AddMemberAsync(string groupId, string nickname, string userId, string phoneNumber, string email)
        {
            var guid = Guid.NewGuid().ToString();
            var member = new JsonObject
            {
                ["nickname"] = JsonValue.CreateStringValue(nickname),
                ["guid"] = JsonValue.CreateStringValue(guid)
            };
            if (!string.IsNullOrWhiteSpace(userId)) member["user_id"] = JsonValue.CreateStringValue(userId);
            else if (!string.IsNullOrWhiteSpace(email)) member["email"] = JsonValue.CreateStringValue(email);
            else member["phone_number"] = JsonValue.CreateStringValue(phoneNumber);
            var members = new JsonArray();
            members.Add(member);
            var reply = await PostAsync("groups/" + Uri.EscapeDataString(groupId) + "/members/add", new JsonObject { ["members"] = members });
            var resultsId = reply.ReadObject("response").ReadString("results_id");
            if (string.IsNullOrWhiteSpace(resultsId)) return null;

            for (var attempt = 0; attempt < 10; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                JsonObject results;
                try
                {
                    results = await GetAsync("groups/" + Uri.EscapeDataString(groupId) + "/members/results/" + Uri.EscapeDataString(resultsId));
                }
                catch (GroupMeApiException exception) when (exception.StatusCode == HttpStatusCode.ServiceUnavailable)
                {
                    continue;
                }
                return results.ReadObject("response").ReadArray("members")
                    .Where(item => item.ValueType == JsonValueType.Object)
                    .Select(item => item.GetObject())
                    .Any(item => item.ReadString("guid") == guid || (!string.IsNullOrWhiteSpace(userId) && item.ReadString("user_id") == userId));
            }
            return null;
        }

        public async Task<ChatGroup> GetGroupAsync(string groupId)
        {
            return JsonReader.ReadGroup((await GetAsync("groups/" + Uri.EscapeDataString(groupId))).ReadObject("response"));
        }

        // Leaving a group is removing your own membership; membershipId is the member "id", not the user id.
        public Task LeaveGroupAsync(string groupId, string membershipId)
        {
            return RemoveMemberAsync(groupId, membershipId);
        }

        // Owners and admins can remove other members with the same endpoint.
        public Task RemoveMemberAsync(string groupId, string membershipId)
        {
            return PostAsync("groups/" + Uri.EscapeDataString(groupId) + "/members/" + Uri.EscapeDataString(membershipId) + "/remove", null);
        }

        // Only the group's creator can delete it.
        public Task DestroyGroupAsync(string groupId)
        {
            return PostAsync("groups/" + Uri.EscapeDataString(groupId) + "/destroy", null);
        }

        // Not part of the documented public API: accepts a direct message request from someone new.
        public Task ApproveChatAsync(string otherUserId)
        {
            return PostAsync(ChatPath(otherUserId) + "/approve", null);
        }

        // Not part of the documented public API: deletes a direct message request without replying.
        public async Task DeleteChatAsync(string otherUserId)
        {
            using (var response = await client.DeleteAsync(BaseAddress + ChatPath(otherUserId)))
            {
                await ReadResponseAsync(response);
            }
        }

        private string ChatPath(string otherUserId)
        {
            return "chats/" + Uri.EscapeDataString(JsonReader.DirectConversationId(CurrentUserId, otherUserId)).Replace("%2B", "+");
        }

        // Not part of the documented public API: accepts or declines a group invitation sent in a direct message.
        public Task RespondToGroupInviteAsync(ChatMessage invite, string conversationId, bool join)
        {
            var path = "group_invites/" + Uri.EscapeDataString(invite.InviteId) + (join ? "/join" : "/decline")
                + "?invite_version=" + Uri.EscapeDataString(invite.InviteVersion ?? string.Empty)
                + "&message_id=" + Uri.EscapeDataString(invite.Id ?? string.Empty)
                + "&conversation_id=" + Uri.EscapeDataString(conversationId).Replace("%2B", "+");
            return PostAsync(path, join ? null : new JsonObject());
        }

        // Not part of the documented public API: people waiting for approval to join a group.
        public async Task<IReadOnlyList<JoinRequest>> GetJoinRequestsAsync(string groupId)
        {
            var response = await GetAsync("groups/" + Uri.EscapeDataString(groupId) + "/pending_memberships");
            IJsonValue items;
            JsonArray list = null;
            if (response != null && response.TryGetValue("response", out items) && items.ValueType == JsonValueType.Array) list = items.GetArray();
            return (list ?? new JsonArray())
                .Where(item => item.ValueType == JsonValueType.Object)
                .Select(item => JsonReader.ReadJoinRequest(item.GetObject()))
                .Where(request => !string.IsNullOrEmpty(request.MembershipId))
                .ToList();
        }

        // Not part of the documented public API: only group owners and admins may approve or deny join requests.
        public Task RespondToJoinRequestAsync(string groupId, string membershipId, bool approve)
        {
            return PostAsync("groups/" + Uri.EscapeDataString(groupId) + "/members/" + Uri.EscapeDataString(membershipId) + "/approval",
                new JsonObject { ["approval"] = JsonValue.CreateBooleanValue(approve) });
        }

        // GroupMe only accepts image attachments hosted on its own image service.
        public async Task<string> UploadImageAsync(byte[] imageBytes, string contentType)
        {
            var content = new ByteArrayContent(imageBytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "image/jpeg" : contentType);
            using (var response = await client.PostAsync(ImageServiceAddress, content))
            {
                var payload = (await ReadResponseAsync(response)).ReadObject("payload");
                var url = payload.ReadString("url") ?? payload.ReadString("picture_url");
                if (string.IsNullOrWhiteSpace(url)) throw new GroupMeApiException(response.StatusCode, "GroupMe did not return an image URL.");
                return url;
            }
        }

        // Uploads a video to GroupMe's video service and waits until it has been transcoded.
        // conversationId is the group id, or "userA+userB" for a direct chat.
        public async Task<VideoUpload> UploadVideoAsync(System.IO.Stream video, string fileName, string contentType, string conversationId, Action onProcessing)
        {
            string statusUrl;
            using (var form = new MultipartFormDataContent())
            {
                var file = new StreamContent(video);
                file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "video/mp4" : contentType);
                form.Add(file, "file", string.IsNullOrWhiteSpace(fileName) ? "video.mp4" : fileName);
                using (var request = new HttpRequestMessage(HttpMethod.Post, VideoServiceAddress) { Content = form })
                {
                    request.Headers.Add("X-Conversation-Id", conversationId);
                    using (var response = await videoClient.SendAsync(request))
                    {
                        statusUrl = (await ReadResponseAsync(response)).ReadString("status_url");
                        if (string.IsNullOrWhiteSpace(statusUrl)) throw new GroupMeApiException(response.StatusCode, "GroupMe did not accept the video.");
                    }
                }
            }

            onProcessing?.Invoke();
            var deadline = DateTimeOffset.UtcNow + VideoProcessingTimeout;
            while (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(3));
                using (var response = await videoClient.GetAsync(statusUrl))
                {
                    var status = await ReadResponseAsync(response) ?? new JsonObject();
                    var state = status.ReadString("status", string.Empty);
                    var url = status.ReadString("url");
                    if (state == "complete" && !string.IsNullOrWhiteSpace(url))
                    {
                        return new VideoUpload { Url = url, PreviewUrl = status.ReadString("thumbnail_url") };
                    }
                    if (state.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 || state.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        throw new GroupMeApiException(response.StatusCode, "GroupMe could not process the video.");
                    }
                }
            }
            throw new GroupMeApiException(HttpStatusCode.RequestTimeout, "GroupMe took too long to process the video.");
        }

        private static string FileServicePath(string conversationId)
        {
            return FileServiceAddress + Uri.EscapeDataString(conversationId).Replace("%2B", "+") + "/";
        }

        // Uploads raw bytes (no multipart) and waits for GroupMe to hand back a file_id. The name sets the type GroupMe reports.
        public async Task<string> UploadFileAsync(System.IO.Stream file, string fileName, string contentType, string conversationId, Action onProcessing)
        {
            string statusUrl;
            var content = new StreamContent(file);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
            var name = string.IsNullOrWhiteSpace(fileName) ? "file" : fileName;
            using (var response = await videoClient.PostAsync(FileServicePath(conversationId) + "files?name=" + Uri.EscapeDataString(name), content))
            {
                statusUrl = (await ReadResponseAsync(response)).ReadString("status_url");
            }
            Uri statusUri;
            if (!Uri.TryCreate(statusUrl, UriKind.Absolute, out statusUri) || statusUri.Host != "file.groupme.com")
            {
                throw new GroupMeApiException(HttpStatusCode.BadGateway, "GroupMe did not accept the file.");
            }

            onProcessing?.Invoke();
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(3);
            while (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                using (var response = await videoClient.GetAsync(statusUri))
                {
                    var status = await ReadResponseAsync(response) ?? new JsonObject();
                    var state = status.ReadString("status", string.Empty);
                    var fileId = status.ReadString("file_id");
                    if (state.StartsWith("complete", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(fileId)) return fileId;
                    if (state.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 || state.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        throw new GroupMeApiException(response.StatusCode, "GroupMe could not process the file.");
                    }
                }
            }
            throw new GroupMeApiException(HttpStatusCode.RequestTimeout, "GroupMe took too long to process the file.");
        }

        // Looks up names and sizes for shared files in one request; files GroupMe doesn't describe are left out.
        public async Task<IReadOnlyDictionary<string, SharedFileInfo>> GetFileInfoAsync(string conversationId, IList<string> fileIds)
        {
            var ids = new JsonArray();
            foreach (var id in fileIds) ids.Add(JsonValue.CreateStringValue(id));
            var result = new Dictionary<string, SharedFileInfo>();
            using (var request = new HttpRequestMessage(HttpMethod.Post, FileServicePath(conversationId) + "fileData"))
            {
                request.Content = new StringContent(new JsonObject { ["file_ids"] = ids }.Stringify(), System.Text.Encoding.UTF8, "application/json");
                using (var response = await videoClient.SendAsync(request))
                {
                    var text = await response.Content.ReadAsStringAsync();
                    if (!response.IsSuccessStatusCode) throw new GroupMeApiException(response.StatusCode, "GroupMe returned " + (int)response.StatusCode + " for file details.");
                    JsonArray items;
                    if (!JsonArray.TryParse(text, out items)) return result;
                    for (var index = 0; index < items.Count; index++)
                    {
                        if (items[index].ValueType != JsonValueType.Object) continue;
                        var item = items[index].GetObject();
                        var data = item.ReadObject("file_data");
                        if (data == null) continue;
                        // Each entry normally names its file; otherwise rely on GroupMe answering in request order.
                        var id = item.ReadString("file_id") ?? (items.Count == fileIds.Count ? fileIds[index] : null);
                        if (id == null) continue;
                        result[id] = new SharedFileInfo
                        {
                            Name = data.ReadString("file_name"),
                            Size = (long)data.ReadNumber("file_size"),
                            ContentType = data.ReadString("mime_type")
                        };
                    }
                }
            }
            return result;
        }

        // GroupMe's clients disagree on the verb for downloads, so fall back to GET if POST isn't accepted.
        public async Task<byte[]> DownloadFileAsync(string conversationId, string fileId)
        {
            var address = FileServicePath(conversationId) + "files/" + Uri.EscapeDataString(fileId);
            using (var response = await videoClient.PostAsync(address, null))
            {
                if (response.IsSuccessStatusCode) return await response.Content.ReadAsByteArrayAsync();
                if (response.StatusCode == HttpStatusCode.Unauthorized) throw new GroupMeApiException(response.StatusCode, "GroupMe returned 401 for the file.");
            }
            using (var response = await videoClient.GetAsync(address))
            {
                if (!response.IsSuccessStatusCode) throw new GroupMeApiException(response.StatusCode, "GroupMe returned " + (int)response.StatusCode + " for the file.");
                return await response.Content.ReadAsByteArrayAsync();
            }
        }

        private static JsonArray Attachments(string imageUrl, VideoUpload video, string fileId = null)
        {
            var attachments = new JsonArray();
            if (!string.IsNullOrWhiteSpace(fileId))
            {
                attachments.Add(new JsonObject
                {
                    ["type"] = JsonValue.CreateStringValue("file"),
                    ["file_id"] = JsonValue.CreateStringValue(fileId)
                });
            }
            if (video != null)
            {
                var attachment = new JsonObject
                {
                    ["type"] = JsonValue.CreateStringValue("video"),
                    ["url"] = JsonValue.CreateStringValue(video.Url)
                };
                if (!string.IsNullOrWhiteSpace(video.PreviewUrl)) attachment["preview_url"] = JsonValue.CreateStringValue(video.PreviewUrl);
                attachments.Add(attachment);
            }
            if (!string.IsNullOrWhiteSpace(imageUrl))
            {
                attachments.Add(new JsonObject
                {
                    ["type"] = JsonValue.CreateStringValue("image"),
                    ["url"] = JsonValue.CreateStringValue(imageUrl)
                });
            }
            return attachments;
        }

        private static IReadOnlyList<ChatMessage> ReadMessages(JsonObject payload, string arrayName)
        {
            return payload.ReadArray(arrayName)
                .Where(item => item.ValueType == JsonValueType.Object)
                .Select(item => JsonReader.ReadMessage(item.GetObject()))
                .ToList();
        }

        // Returns null for 304 Not Modified, which GroupMe uses when a page has no messages.
        private async Task<JsonObject> GetAsync(string path)
        {
            using (var response = await client.GetAsync(BaseAddress + path))
            {
                return await ReadResponseAsync(response);
            }
        }

        private async Task<JsonObject> PostAsync(string path, JsonObject body)
        {
            var content = body == null
                ? new StringContent(string.Empty)
                : new StringContent(body.Stringify(), Encoding.UTF8, "application/json");
            using (var response = await client.PostAsync(path.StartsWith("https://", StringComparison.Ordinal) ? path : BaseAddress + path, content))
            {
                return await ReadResponseAsync(response);
            }
        }

        private static async Task<JsonObject> ReadResponseAsync(HttpResponseMessage response)
        {
            if (response.StatusCode == HttpStatusCode.NotModified) return null;
            var text = response.Content == null ? string.Empty : await response.Content.ReadAsStringAsync();
            JsonObject payload;
            if (!JsonObject.TryParse(text, out payload)) payload = null;
            if (response.IsSuccessStatusCode) return payload ?? new JsonObject();

            var errors = payload.ReadObject("meta").ReadArray("errors")
                .Where(item => item.ValueType == JsonValueType.String)
                .Select(item => item.GetString())
                .ToList();
            var message = errors.Count > 0 ? string.Join(" ", errors) : "GroupMe returned " + (int)response.StatusCode + " " + response.ReasonPhrase + ".";
            throw new GroupMeApiException(response.StatusCode, message);
        }
    }
}
