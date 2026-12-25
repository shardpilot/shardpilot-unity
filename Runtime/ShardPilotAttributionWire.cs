using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Writer = ShardPilot.ShardPilotJson.JsonWriter;

namespace ShardPilot
{
    internal static class ShardPilotAttributionWire
    {
        internal static bool Reference(string value) => value != null &&
            Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z");

        private static string Witness(string id, long sequence, long graph)
        {
            var w = new Writer();
            w.BeginObject();
            w.Property("authorization_id", id);
            w.Property("decision_seq", sequence);
            w.Property("graph_version", graph);
            w.EndObject();
            return w.ToString();
        }

        internal static string Choice(string actor, string id, string policy, string evidence, string prior)
        {
            var w = new Writer();
            w.BeginObject();
            w.Property("purpose", "cross_source_attribution");
            w.Property("actor_kind", "anon");
            w.Property("actor_identifier", actor);
            w.Property("decision", policy == null ? "denied" : "granted");
            w.Property("idempotency_key", id);
            if (policy != null)
            {
                w.Property("policy_version", policy);
                w.Property("evidence_ref", evidence);
                w.Name("expected");
                w.Raw(string.IsNullOrEmpty(prior) ? Witness("", 0, 0) : prior);
            }
            w.EndObject();
            return w.ToString();
        }

        internal static bool IntakeDisabled(string body) => body != null && body.Length <= 8192 &&
            ShardPilotJsonParser.TryParseUniqueObject(body, out var fields, out _) && fields.Count == 1 &&
            fields.TryGetValue("error", out var code) && code as string == "attribution_not_enabled";

        internal static string Receipt(string body, bool denied, out bool replayed)
        {
            replayed = false;
            if (body == null || body.Length > 8192 ||
                !ShardPilotJsonParser.TryParseUniqueObject(body, out var fields, out _) ||
                fields.Count != (denied ? 6 : 5) ||
                !fields.TryGetValue("authorization_id", out var id) ||
                !Guid.TryParseExact(id as string, "D", out var uuid) || uuid == Guid.Empty ||
                !fields.TryGetValue("decision_seq", out var seq) || !(seq is long s) || s <= 0 ||
                !fields.TryGetValue("graph_version", out var graph) || !(graph is long g) || g < 0 ||
                !fields.TryGetValue("decision", out var state) || state as string != (denied ? "denied" : "granted") ||
                !fields.TryGetValue("replayed", out var replay) || !(replay is bool) ||
                (denied && (!fields.TryGetValue("purge_status", out var purge) ||
                purge as string != "completed"))) return null;
            replayed = (bool)replay;
            return Witness((string)id, s, g);
        }

        internal static bool Accepted(string body, string first) => body != null && body.Length <= 8192 &&
            ShardPilotJsonParser.TryParseUniqueObject(body, out var fields, out _) && fields.Count == 2 &&
            fields.TryGetValue("accepted", out var accepted) && accepted is true &&
            fields.TryGetValue("first_open_id", out var id) && id as string == first;

        private static readonly System.Text.UTF8Encoding StrictUtf8 = new System.Text.UTF8Encoding(false, true);

        // Split before decoding. Uri.UnescapeDataString can leave malformed
        // UTF-8 untouched, making a broken answer look like a valid label.
        private static string Decode(string field)
        {
            var bytes = StrictUtf8.GetBytes(field);
            int count = 0;
            for (int i = 0; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                if (b == '%')
                {
                    if (i + 2 >= bytes.Length || !Uri.IsHexDigit((char)bytes[i + 1]) ||
                        !Uri.IsHexDigit((char)bytes[i + 2])) throw new FormatException();
                    b = (byte)(Uri.FromHex((char)bytes[i + 1]) * 16 + Uri.FromHex((char)bytes[i + 2]));
                    i += 2;
                }
                else if (b == '+') b = (byte)' ';
                bytes[count++] = b;
            }
            return StrictUtf8.GetString(bytes, 0, count);
        }

        private static bool PartnerHint(string value)
        {
            if (!ShardPilotJsonParser.TryParseUniqueObject(value, out var fields, out _)) return false;
            if (fields.TryGetValue("source", out var source) &&
                source is System.Collections.Generic.Dictionary<string, object> nested) fields = nested;
            return fields.TryGetValue("data", out var data) && !string.IsNullOrWhiteSpace(data as string) &&
                fields.TryGetValue("nonce", out var nonce) && !string.IsNullOrWhiteSpace(nonce as string);
        }

        // Every key that can be named, in the order in which it is sent. Any other key is "other".
        private static readonly string[] ReferrerKeys =
        {
            "gclid", "gbraid", "wbraid", "gad_source", "gad_campaignid",
            "utm_source", "utm_medium", "utm_campaign", "utm_content", "utm_term", "other"
        };

        // The text ends here. What leaves is the outcome, the proof and names out of the list above.
        private static string Classify(PlayReferrer data, out string proof, out string[] keys)
        {
            proof = null;
            keys = Array.Empty<string>();
            if (data.Unsupported) return "not_supported";
            if (data.Text == null) return "read_failed";
            if (data.Text.Length == 0) return "empty";
            if (data.Text.Length > 8192) return "malformed";
            bool google = false, partner = false;
            string token = null;
            var named = new HashSet<string>();
            try
            {
                foreach (var field in data.Text.Split('&'))
                {
                    int split = field.IndexOf('=');
                    string name = Decode(split < 0 ? field : field.Substring(0, split));
                    string value = split < 0 ? "" : Decode(field.Substring(split + 1));
                    if (name == "sp_token")
                    {
                        if (token != null || !Regex.IsMatch(value, @"\A[A-Za-z0-9._~-]{1,2048}\z")) return "malformed";
                        token = value;
                    }
                    // A key counts without a value too. Two separators in a row hold no key.
                    else if (field.Length != 0) named.Add(Array.IndexOf(ReferrerKeys, name) < 0 ? "other" : name);
                    if (name == "gclid" && !string.IsNullOrWhiteSpace(value)) google = true;
                    else if (name == "utm_content" && PartnerHint(value)) partner = true;
                }
            }
            catch (FormatException) { return "malformed"; }
            catch (ArgumentException) { return "malformed"; }
            if (token != null && data.InstallSeconds > 0 && data.ClickSeconds > data.InstallSeconds) return "malformed";
            proof = token;
            keys = Array.FindAll(ReferrerKeys, named.Contains);
            return token != null ? "token" : google ? "google_click" : partner ? "partner_data" : "label";
        }

        // Omit an unrepresentable label instead of truncating it into another build.
        internal static string ReleaseLabel(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 128 || value != value.Trim() ||
                value.IndexOf('\0') >= 0 || value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0) return "";
            try { return StrictUtf8.GetByteCount(value) <= 128 ? value : ""; }
            catch (System.Text.EncoderFallbackException) { return ""; }
        }

        internal static string Signal(string actor, string first, long at, string witness, PlayReferrer data,
            string version, string build)
        {
            var w = new Writer();
            w.BeginObject();
            w.Property("actor_identifier", actor);
            w.OptionalProperty("app_version", version);
            w.OptionalProperty("app_build", build);
            w.Property("first_open_id", first);
            w.Property("first_open_at", ShardPilotJson.FormatTimestamp(DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime));
            w.Name("grant");
            w.Raw(witness);
            string state = Classify(data, out var token, out var keys);
            w.Name("play");
            w.BeginObject();
            w.Property("referrer_state", state);
            if (keys.Length != 0)
            {
                w.Name("referrer_keys");
                w.WriteValue(keys);
            }
            if (token != null) w.Property("sp_token", token);
            if (data.ClickSeconds > 0 && data.ClickSeconds <= data.InstallSeconds)
                w.Property("referrer_click_timestamp_server_seconds", data.ClickSeconds);
            if (data.InstallSeconds > 0) w.Property("install_begin_timestamp_server_seconds", data.InstallSeconds);
            w.EndObject();
            w.EndObject();
            return w.ToString();
        }
    }
}
