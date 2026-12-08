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
        private readonly HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        private readonly string token;
        private CancellationTokenSource cancellation;
        private string clientId;
        private int requestId;

        public event EventHandler<ChatMessage> MessageReceived;
        public event EventHandler Connected;

        public PushClient(string token)
        {
            this.token = token;
        }

        public async Task StartAsync(string userId)
        {
            Stop();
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
                    await PollAsync(cancellationToken);
                }
                catch (Exception exception)
                {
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
                    ["connectionType"] = JsonValue.CreateStringValue("long-polling"),
                    ["id"] = JsonValue.CreateStringValue(NextId())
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
                    var type = data == null ? null : data.ReadString("type", string.Empty);
                    if (type != "line.create" && type != "direct_message.create") continue;
                    var subject = data.ReadObject("subject");
                    if (subject == null) continue;
                    MessageReceived?.Invoke(this, JsonReader.ReadMessage(subject));
                }
                if (reconnect) return;
            }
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
            var response = await client.PostAsync(Endpoint, new StringContent(payload.Stringify(), Encoding.UTF8, "application/json"), cancellationToken);
            response.EnsureSuccessStatusCode();
            return JsonValue.Parse(await response.Content.ReadAsStringAsync());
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
            types.Add(JsonValue.CreateStringValue("long-polling"));
            return types;
        }

        private string NextId()
        {
            requestId++;
            return requestId.ToString();
        }

        public void Stop()
        {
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
