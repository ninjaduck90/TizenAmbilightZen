using System;
using System.Collections.Generic;

namespace TizenAmbilight
{
    /// <summary>
    /// The optional local API for Home Assistant and scripts: read the state, switch the ambilight, pause it.
    /// Served by <see cref="WebPanel"/>'s one thread, but switched on by itself and behind its own token, which
    /// opens nothing but this. Documented in docs/home-assistant.md; keep names and answers stable.
    ///
    /// <list type="bullet">
    /// <item><c>enabled</c> is the <i>Ambilight</i> switch of the Settings app and is stored like it.</item>
    /// <item><c>paused</c> is held in memory only: a restart of the service ends it.</item>
    /// </list>
    /// </summary>
    public sealed class WebApi
    {
        public const string Prefix = "/api/";

        readonly string _token;
        readonly WebSettings _settings;
        readonly Func<Dictionary<string, object>> _status;
        readonly Action<bool> _pause;
        readonly Action<string> _log;

        public WebApi(string token, WebSettings settings, Func<Dictionary<string, object>> status, Action<bool> pause, Action<string> log)
        {
            if (!UserSettings.IsToken(token)) throw new ArgumentException("no valid token");
            _token = token; _settings = settings; _status = status; _pause = pause; _log = log;
        }

        /// <summary>Answer one request. Returns the JSON body and sets the HTTP status.</summary>
        public string Handle(string method, string path, string authorization, string body, out string status)
        {
            if (!Allowed(authorization)) { status = "401 Unauthorized"; return Error("Missing or wrong token"); }
            string field = path == "/api/ambilight" ? "enabled" : path == "/api/capture" ? "paused" : null;
            if (field == null && path != "/api/status") { status = "404 Not Found"; return Error("Unknown address"); }
            if (method != (field == null ? "GET" : "POST"))
            {
                status = "405 Method Not Allowed";
                return Error("Use " + (field == null ? "GET" : "POST"));
            }
            if (field != null)
            {
                bool on;
                if (!ReadBool(body, field, out on))
                {
                    status = "400 Bad Request";
                    return Error("Send {\"" + field + "\": true} or {\"" + field + "\": false}");
                }
                if (field == "paused") _pause(on);
                else
                {
                    string err = _settings.SetOutput(on);
                    if (err != null) { status = "500 Internal Server Error"; return Error(err); }
                }
                _log("api: " + field + "=" + (on ? "true" : "false"));
            }
            status = "200 OK";
            return Json.ToJson(State());
        }

        Dictionary<string, object> State()
        {
            Dictionary<string, object> s = _status();
            object o;
            Func<string, object> get = k => s.TryGetValue(k, out o) ? o : null;
            bool enabled = _settings.OutputEnabled(), paused = Equals(get("paused"), true);
            string power = get("power") as string;
            return new Dictionary<string, object>
            {
                // The stored switch, not the value the light works with: that one follows up to a second later,
                // and Home Assistant asks again right after switching.
                { "outputEnabled", enabled },
                { "capturePaused", paused },
                { "wledConfigured", Equals(get("wled_configured"), true) },
                { "powerState", power == "on" || power == "standby" ? power : "unknown" },
                { "version", get("version") as string ?? "" },
                { "sendRate", get("send_fps") },
                { "backend", enabled && !paused ? get("backend") : null },
            };
        }

        static string Error(string text) { return Json.ToJson(new Dictionary<string, object> { { "error", text } }); }

        static bool ReadBool(string body, string field, out bool value)
        {
            value = false;
            try
            {
                object v;
                if (!ConfigFile.Parse(body).TryGetValue(field, out v) || !(v is bool)) return false;
                value = (bool)v;
                return true;
            }
            catch (FormatException) { return false; }
        }

        bool Allowed(string authorization)
        {
            const string scheme = "Bearer ";
            if (authorization == null || !authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return false;
            return WebPanel.SameText(authorization.Substring(scheme.Length).Trim(), _token);
        }
    }
}
