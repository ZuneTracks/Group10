using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;

namespace Group10
{
    // GroupMe's OAuth page requires reCAPTCHA, which Windows 10 Mobile's browser can't complete.
    // This mirrors web.groupme.com's "Continue with Microsoft": Microsoft sign-in with GroupMe's web
    // Microsoft app registration, then GroupMe's undocumented registrations/verifications endpoints.
    public sealed class MicrosoftSignInResult
    {
        public string AccessToken { get; set; }
        public string VerificationCode { get; set; }
        public bool NeedsGroupMeAccount { get; set; }
        public bool NeedsBirthday { get; set; }
    }

    public static class MicrosoftSignIn
    {
        private const string ClientId = "ed42a417-9cae-4d2d-a834-84ec9a60bb53";
        private const string AuthorizeAddress = "https://login.microsoftonline.com/common/oauth2/v2.0/authorize";
        private const string ApiAddress = "https://api.groupme.com/v3/";
        private const string AppId = "groupme-web";
        private const string AppVersion = "1.2.3";
        private const int AgeConsentCode = 40690;
        public const string RedirectUri = "https://web.groupme.com/msa/redirect";
        private static readonly HttpClient client = new HttpClient();

        public static Uri BuildAuthorizeUri(string state)
        {
            return new Uri(AuthorizeAddress +
                "?client_id=" + ClientId +
                "&response_type=token" +
                "&redirect_uri=" + Uri.EscapeDataString(RedirectUri) +
                "&scope=" + Uri.EscapeDataString("User.Read") +
                "&prompt=select_account" +
                "&state=" + Uri.EscapeDataString(state) +
                "&nonce=" + Guid.NewGuid().ToString("N"));
        }

        public static string GetCallbackParameter(string responseData, string name)
        {
            Uri callback;
            if (!Uri.TryCreate(responseData, UriKind.Absolute, out callback)) return null;
            var prefix = name + "=";
            var part = (callback.Fragment.TrimStart('#') + "&" + callback.Query.TrimStart('?'))
                .Split('&')
                .FirstOrDefault(item => item.StartsWith(prefix, StringComparison.Ordinal));
            return part == null ? null : Uri.UnescapeDataString(part.Substring(prefix.Length).Replace('+', ' '));
        }

        public static async Task<MicrosoftSignInResult> RegisterAsync(string microsoftToken, string verificationCode)
        {
            var registration = new JsonObject();
            registration["microsoft_access_token"] = JsonValue.CreateStringValue(microsoftToken);
            registration["microsoft_refresh_token"] = JsonValue.CreateStringValue("skip");
            registration["platform"] = JsonValue.CreateStringValue("Web");
            registration["app_id"] = JsonValue.CreateStringValue(AppId);
            registration["app_version"] = JsonValue.CreateStringValue(AppVersion);
            registration["device_id"] = JsonValue.CreateStringValue(GetDeviceId());
            if (!string.IsNullOrEmpty(verificationCode))
            {
                var verification = new JsonObject();
                verification["code"] = JsonValue.CreateStringValue(verificationCode);
                registration["verification"] = verification;
            }

            var body = new JsonObject();
            body["registration"] = registration;
            JsonObject payload;
            try
            {
                payload = await PostAsync("registrations/microsoft", body);
            }
            catch (GroupMeApiException exception) when (exception.Data.Contains("code") && (int)exception.Data["code"] == AgeConsentCode)
            {
                return new MicrosoftSignInResult { NeedsBirthday = true };
            }

            var response = payload.ReadObject("response");
            var result = new MicrosoftSignInResult
            {
                AccessToken = ReadToken(response),
                VerificationCode = response.ReadObject("verification").ReadString("code"),
            };
            var registrationId = response.ReadString("registration_id") ?? response.ReadObject("registration").ReadString("id");
            result.NeedsGroupMeAccount = result.AccessToken == null && result.VerificationCode == null &&
                (registrationId != null || response.ContainsKey("needs_phone"));
            return result;
        }

        // Asks GroupMe to text a PIN; returns the masked phone number hint.
        public static async Task<string> SendPinAsync(string verificationCode)
        {
            var verification = new JsonObject();
            verification["method"] = JsonValue.CreateStringValue("sms");
            var body = new JsonObject();
            body["verification"] = verification;
            var payload = await PostAsync("verifications/" + Uri.EscapeDataString(verificationCode) + "/initiate", body);
            return payload.ReadString("hint") ?? payload.ReadObject("response").ReadString("hint");
        }

        // Returns either a GroupMe access token or the verified code to resend with RegisterAsync.
        public static async Task<MicrosoftSignInResult> ConfirmPinAsync(string verificationCode, string pin)
        {
            var verification = new JsonObject();
            verification["pin"] = JsonValue.CreateStringValue(pin);
            var body = new JsonObject();
            body["verification"] = verification;
            var response = (await PostAsync("verifications/" + Uri.EscapeDataString(verificationCode) + "/confirm", body)).ReadObject("response");
            var verified = response.ReadString("status") == "verified" ? response.ReadString("code") : null;
            return new MicrosoftSignInResult
            {
                AccessToken = ReadToken(response),
                VerificationCode = verified ?? verificationCode,
            };
        }

        private static string ReadToken(JsonObject response)
        {
            IJsonValue value;
            if (response == null || !response.TryGetValue("access_token", out value)) return null;
            if (value.ValueType == JsonValueType.String) return value.GetString();
            return value.ValueType == JsonValueType.Object ? value.GetObject().ReadString("access_token") : null;
        }

        private static string GetDeviceId()
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            var id = settings["SignInDeviceId"] as string;
            if (string.IsNullOrEmpty(id))
            {
                id = Guid.NewGuid().ToString();
                settings["SignInDeviceId"] = id;
            }

            return id;
        }

        private static async Task<JsonObject> PostAsync(string path, JsonObject body)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, ApiAddress + path))
            {
                request.Headers.Add("X-Client-Capabilities", "email-action-gates-v1");
                request.Content = new StringContent(body.Stringify(), Encoding.UTF8, "application/json");
                using (var response = await client.SendAsync(request))
                {
                    var text = await response.Content.ReadAsStringAsync();
                    JsonObject payload;
                    if (!JsonObject.TryParse(text, out payload)) payload = new JsonObject();
                    if (response.IsSuccessStatusCode) return payload;

                    var meta = payload.ReadObject("meta");
                    var errors = meta.ReadArray("errors")
                        .Where(item => item.ValueType == JsonValueType.String)
                        .Select(item => item.GetString())
                        .ToList();
                    var message = errors.Count > 0 ? string.Join(" ", errors) : "GroupMe returned " + (int)response.StatusCode + ".";
                    var exception = new GroupMeApiException(response.StatusCode, message);
                    var code = (int)meta.ReadNumber("code");
                    if (code != 0) exception.Data["code"] = code;
                    throw exception;
                }
            }
        }
    }
}
