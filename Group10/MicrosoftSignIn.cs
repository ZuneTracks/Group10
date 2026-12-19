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
    // It also hosts the phone/email + password login, which uses the same text-code verifications.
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
        private const string PasswordAddress = "https://v2.groupme.com/access_tokens";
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

        // Phone/email + password login used by GroupMe's own apps (v2 access_tokens). A 202 reply carries a
        // verification code: text a PIN, confirm it, then repeat this call with the code.
        public static async Task<MicrosoftSignInResult> SignInWithPasswordAsync(string username, string password, string verificationCode)
        {
            var body = new JsonObject();
            body["username"] = JsonValue.CreateStringValue(username);
            body["password"] = JsonValue.CreateStringValue(password);
            body["grant_type"] = JsonValue.CreateStringValue("password");
            body["app_id"] = JsonValue.CreateStringValue(AppId);
            body["app_version"] = JsonValue.CreateStringValue(AppVersion);
            body["device_id"] = JsonValue.CreateStringValue(GetDeviceId());
            if (!string.IsNullOrEmpty(verificationCode))
            {
                var verification = new JsonObject();
                verification["code"] = JsonValue.CreateStringValue(verificationCode);
                body["verification"] = verification;
            }

            var payload = await PostAsync(PasswordAddress, body);
            var response = payload.ReadObject("response") ?? payload;
            return new MicrosoftSignInResult
            {
                AccessToken = ReadToken(response) ?? ReadToken(payload),
                VerificationCode = response.ReadObject("verification").ReadString("code") ?? payload.ReadObject("verification").ReadString("code"),
            };
        }

        // Accepts an email, or a phone number in any common format (10-digit numbers are treated as US/Canada).
        public static string NormalizeUsername(string input)
        {
            var value = (input ?? string.Empty).Trim();
            if (value.Contains("@")) return value;
            var digits = new string(value.Where(char.IsDigit).ToArray());
            if (digits.Length == 0) return value;
            if (value.StartsWith("+", StringComparison.Ordinal)) return "+" + digits;
            return digits.Length == 10 ? "+1" + digits : "+" + digits;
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
            var address = path.StartsWith("https://", StringComparison.Ordinal) ? path : ApiAddress + path;
            using (var request = new HttpRequestMessage(HttpMethod.Post, address))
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
