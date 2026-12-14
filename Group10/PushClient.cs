using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;

namespace Group10
{
    public sealed class PushClient : IDisposable
    {
        private const string Endpoint = "https://push.groupme.com/faye";
        private static readonly TimeSpan MinimumRetryDelay = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromSeconds(60);
        private readonly HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(55) };
        private readonly string token;
        private CancellationTokenSource cancellation;
        private string clientId;
        private int requestId;
        private string userId;
        private string conversationChannel;
        private string subscribedChannel;
        private bool updatingSubscription;
        private string typingSentLogged;
        private string typingReceivedLogged;

        public event EventHandler<ChatMessage> MessageReceived;
        public event EventHandler<ChatMessage> MessageChanged;
        public event EventHandler<ChatMessage> LikesChanged;
        public event EventHandler<string> Typing;
        public event EventHandler<ReadReceipt> ReadReceiptReceived;
        public event EventHandler Connected;
        // Raised for events on the user channel this client doesn't understand, such as invitations.
        public event EventHandler<string> OtherUserEvent;
        private readonly HashSet<string> loggedTypes = new HashSet<string>();

        public PushClient(string token)
        {
            this.token = token;
        }

        public async Task StartAsync(string userId)
        {
            Stop();
            this.userId = userId;
            var source = new CancellationTokenSource();
            cancellation = source;
            var cancellationToken = source.Token;
            var retryDelay = MinimumRetryDelay;
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await ConnectAsync(userId, cancellationToken);
                    retryDelay = MinimumRetryDelay;
                    Connected?.Invoke(this, EventArgs.Empty);
                    await UpdateConversationSubscriptionAsync();
                    await PollAsync(cancellationToken);
                }
                catch (Exception exception)
                {
                    clientId = null;
                    subscribedChannel = null;
                    if (cancellationToken.IsCancellationRequested) return;
                    Diagnostics.Info("Live updates disconnected (" + exception.GetType().Name + "); retrying in " + (int)retryDelay.TotalSeconds + "s");
                }

                try
                {
                    await Task.Delay(retryDelay, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                retryDelay = TimeSpan.FromSeconds(Math.Min(retryDelay.TotalSeconds * 2, MaximumRetryDelay.TotalSeconds));
            }
        }

        // Group and DM channels carry typing, edits, deletions and read receipts for the open chat.
        // Not part of the documented public API; DM channels join the two user ids with "_".
        public static string ConversationChannel(ChatGroup conversation, string currentUserId)
        {
            if (conversation == null) return null;
            return conversation.IsDirect
                ? "/direct_message/" + JsonReader.DirectConversationId(currentUserId, conversation.DirectUserId).Replace('+', '_')
                : "/group/" + conversation.Id;
        }

        public Task WatchConversationAsync(string channel)
        {
            conversationChannel = channel;
            return UpdateConversationSubscriptionAsync();
        }

        private async Task UpdateConversationSubscriptionAsync()
        {
            var channel = conversationChannel;
            var id = clientId;
            if (id == null || cancellation == null || channel == subscribedChannel || updatingSubscription) return;
            updatingSubscription = true;
            var cancellationToken = cancellation.Token;
            var previous = subscribedChannel;
            subscribedChannel = null;
            try
            {
                if (previous != null) await SendSubscriptionAsync("/meta/unsubscribe", previous, id, cancellationToken);
                if (channel != null)
                {
                    var reply = FirstReply(await SendSubscriptionAsync("/meta/subscribe", channel, id, cancellationToken), "/meta/subscribe");
                    if (!IsSuccessful(reply)) Diagnostics.Info("Chat live updates were rejected for " + Describe(channel) + ": " + reply.ReadString("error", "no reply"));
                    else if (clientId == id)
                    {
                        subscribedChannel = channel;
                        Diagnostics.Info("Chat live updates started for " + Describe(channel));
                    }
                }
            }
            catch (Exception exception)
            {
                if (!cancellationToken.IsCancellationRequested) Diagnostics.Info("Chat live updates could not start (" + exception.GetType().Name + ")");
            }
            updatingSubscription = false;
            // The user may have opened another chat, or live updates reconnected, while this was in flight.
            if ((conversationChannel != channel || clientId != id) && clientId != null && conversationChannel != subscribedChannel) await UpdateConversationSubscriptionAsync();
        }

        private Task<JsonValue> SendSubscriptionAsync(string metaChannel, string subscription, string id, CancellationToken cancellationToken)
        {
            return SendAsync(new JsonObject
            {
                ["channel"] = JsonValue.CreateStringValue(metaChannel),
                ["clientId"] = JsonValue.CreateStringValue(id),
                ["subscription"] = JsonValue.CreateStringValue(subscription),
                ["id"] = JsonValue.CreateStringValue(NextId()),
                ["ext"] = Authentication()
            }, cancellationToken);
        }

        public async Task SendTypingAsync()
        {
            var channel = subscribedChannel;
            var id = clientId;
            if (channel == null || id == null || cancellation == null)
            {
                if (typingSentLogged != "not ready")
                {
                    typingSentLogged = "not ready";
                    Diagnostics.Info("Typing indicator not sent: chat live updates aren't connected for " + Describe(conversationChannel));
                }
                return;
            }
            try
            {
                var reply = FirstReply(await SendAsync(new JsonObject
                {
                    ["channel"] = JsonValue.CreateStringValue(channel),
                    ["clientId"] = JsonValue.CreateStringValue(id),
                    ["id"] = JsonValue.CreateStringValue(NextId()),
                    ["data"] = new JsonObject
                    {
                        ["type"] = JsonValue.CreateStringValue("typing"),
                        ["user_id"] = JsonValue.CreateStringValue(userId),
                        ["started"] = JsonValue.CreateNumberValue(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                    },
                    ["ext"] = Authentication()
                }, cancellation.Token), channel);
                if (!IsSuccessful(reply)) Diagnostics.Info("Typing indicator was rejected for " + Describe(channel) + ": " + reply.ReadString("error", "no reply"));
                else if (typingSentLogged != channel)
                {
                    typingSentLogged = channel;
                    Diagnostics.Info("Typing indicator sent for " + Describe(channel));
                }
            }
            catch (Exception exception)
            {
                Diagnostics.Info("Typing indicator could not be sent (" + exception.GetType().Name + ")");
            }
        }

        private async Task ConnectAsync(string userId, CancellationToken cancellationToken)
        {
            var handshake = FirstReply(await SendAsync(new JsonObject
            {
                ["channel"] = JsonValue.CreateStringValue("/meta/handshake"),
                ["version"] = JsonValue.CreateStringValue("1.0"),
                ["supportedConnectionTypes"] = ConnectionTypes(),
                ["id"] = JsonValue.CreateStringValue(NextId())
            }, cancellationToken), "/meta/handshake");
            clientId = handshake.ReadString("clientId");
            if (string.IsNullOrWhiteSpace(clientId)) throw new InvalidOperationException("Push handshake was rejected.");

            var subscribe = FirstReply(await SendAsync(new JsonObject
            {
                ["channel"] = JsonValue.CreateStringValue("/meta/subscribe"),
                ["clientId"] = JsonValue.CreateStringValue(clientId),
                ["subscription"] = JsonValue.CreateStringValue("/user/" + userId),
                ["id"] = JsonValue.CreateStringValue(NextId()),
                ["ext"] = Authentication()
            }, cancellationToken), "/meta/subscribe");
            if (!IsSuccessful(subscribe)) throw new InvalidOperationException("Push subscription was rejected.");
        }

        // Returns when the server asks the client to handshake again.
        private async Task PollAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var events = await SendAsync(new JsonObject
                {
                    ["channel"] = JsonValue.CreateStringValue("/meta/connect"),
                    ["clientId"] = JsonValue.CreateStringValue(clientId),
                    ["connectionType"] = JsonValue.CreateStringValue("callback-polling"),
                    ["id"] = JsonValue.CreateStringValue(NextId()),
                    // The server advises 10 minutes, but its gateway cuts requests off at 60 seconds.
                    ["advice"] = new JsonObject { ["timeout"] = JsonValue.CreateNumberValue(25000) }
                }, cancellationToken);

                var reconnect = false;
                foreach (var item in Items(events))
                {
                    if (item.ReadString("channel") == "/meta/connect")
                    {
                        if (!IsSuccessful(item)) reconnect = true;
                        continue;
                    }

                    var data = item.ReadObject("data");
                    if (data != null) Dispatch(item.ReadString("channel"), data);
                }
                if (reconnect) return;
            }
        }

        private void Dispatch(string channel, JsonObject data)
        {
            var subject = data.ReadObject("subject");
            var type = data.ReadString("type", string.Empty);
            if (type != "typing" && type != "ping" && loggedTypes.Add(type)) Diagnostics.Info("Live update received: " + (type.Length == 0 ? "(no type)" : type) + " on " + Describe(channel));
            switch (type)
            {
                case "line.create":
                case "direct_message.create":
                    if (subject != null) MessageReceived?.Invoke(this, JsonReader.ReadMessage(subject));
                    break;
                case "message.update":
                case "message.deleted":
                    if (subject != null) MessageChanged?.Invoke(this, JsonReader.ReadMessage(subject));
                    break;
                case "favorite":
                case "like.create":
                case "like.delete":
                    var line = subject.ReadObject("line");
                    if (line != null) LikesChanged?.Invoke(this, JsonReader.ReadMessage(line));
                    break;
                case "typing":
                    var typingUserId = data.ReadString("user_id");
                    if (typingReceivedLogged != channel)
                    {
                        typingReceivedLogged = channel;
                        Diagnostics.Info("Typing received on " + Describe(channel) + (channel == subscribedChannel ? string.Empty : " (not the open chat " + Describe(subscribedChannel) + ")"));
                    }
                    if (channel != null && channel == subscribedChannel && !string.IsNullOrEmpty(typingUserId) && typingUserId != userId)
                    {
                        Typing?.Invoke(this, typingUserId);
                    }
                    break;
                case "read_receipt.create":
                    var receipt = JsonReader.ReadReadReceipt(subject);
                    if (receipt != null) ReadReceiptReceived?.Invoke(this, receipt);
                    break;
                case "ping":
                    break;
                default:
                    if (channel != null && channel.StartsWith("/user/")) OtherUserEvent?.Invoke(this, type);
                    break;
            }
        }

        private static string Describe(string channel)
        {
            if (channel == null) return "none";
            return channel.StartsWith("/direct_message/") ? "direct message " + channel.Substring(16) : channel.TrimStart('/');
        }

        private static IEnumerable<JsonObject> Items(JsonValue value)
        {
            if (value.ValueType == JsonValueType.Object) return new[] { value.GetObject() };
            if (value.ValueType != JsonValueType.Array) return Enumerable.Empty<JsonObject>();
            return value.GetArray().Where(item => item.ValueType == JsonValueType.Object).Select(item => item.GetObject()).ToList();
        }

        private static JsonObject FirstReply(JsonValue value, string channel)
        {
            return Items(value).FirstOrDefault(item => item.ReadString("channel") == channel) ?? new JsonObject();
        }

        private static bool IsSuccessful(JsonObject reply)
        {
            IJsonValue value;
            return reply.TryGetValue("successful", out value) && value.ValueType == JsonValueType.Boolean && value.GetBoolean();
        }

        private async Task<JsonValue> SendAsync(JsonObject message, CancellationToken cancellationToken)
        {
            var payload = new JsonArray();
            payload.Add(message);
            // GroupMe's gateway times out (504) on POSTs to /faye, so use Faye's GET (JSONP) transport instead.
            var uri = new Uri(Endpoint + "?message=" + Uri.EscapeDataString(payload.Stringify()));
            var response = await client.GetAsync(uri, cancellationToken);
            response.EnsureSuccessStatusCode();
            return JsonValue.Parse(UnwrapJsonp(await response.Content.ReadAsStringAsync()));
        }

        private static string UnwrapJsonp(string text)
        {
            var trimmed = text.TrimStart();
            if (trimmed.StartsWith("[") || trimmed.StartsWith("{")) return text;
            var start = text.IndexOf('(');
            var end = text.LastIndexOf(')');
            return start >= 0 && end > start ? text.Substring(start + 1, end - start - 1) : text;
        }

        private JsonObject Authentication()
        {
            return new JsonObject
            {
                ["access_token"] = JsonValue.CreateStringValue(token),
                ["timestamp"] = JsonValue.CreateNumberValue(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            };
        }

        private static JsonArray ConnectionTypes()
        {
            var types = new JsonArray();
            types.Add(JsonValue.CreateStringValue("callback-polling"));
            return types;
        }

        private string NextId()
        {
            requestId++;
            return requestId.ToString();
        }

        public void Stop()
        {
            clientId = null;
            subscribedChannel = null;
            if (cancellation == null) return;
            cancellation.Cancel();
            cancellation.Dispose();
            cancellation = null;
        }

        public void Dispose()
        {
            Stop();
            client.Dispose();
        }
    }
}
