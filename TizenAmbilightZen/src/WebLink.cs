using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace TizenAmbilight
{
    static partial class Ambilight
    {
        // ================================================================ web panel and local API (see WebPanel, WebApi)
        //
        // Started and stopped by the I/O worker, never by the render loop. The status page reads the
        // counters the render loop keeps anyway, so the light does no extra work for it.

        const int WebRetryMs = 30000;
        static WebPanel _web;
        static int _webPort;
        static string _webPin, _webToken;           // what is running, null = that part is off
        static DateTime _webRetryUtc = DateTime.MinValue;
        static volatile string _webUrl = "";        // shown in the settings app
        static volatile string _webError = "";
        static WebSettings _webSettings;            // set before _web, used by the panel's thread
        static Stats _webStats;                     // set once, before the I/O worker starts

        /// <summary>Packets a second, measured between two requests. One per thread that asks.</summary>
        sealed class SendRate
        {
            readonly double _minSec;
            long _sent;
            double _fps = -1;
            DateTime _utc = DateTime.MinValue;
            public SendRate(double minSec) { _minSec = minSec; }
            /// <summary>-1 = not known yet: a rate needs two requests.</summary>
            public double Next(Stats st, DateTime now)
            {
                double dt = (now - _utc).TotalSeconds;
                if (dt < 0 || dt > _minSec)
                {
                    long sent = System.Threading.Interlocked.Read(ref st.SendOk);
                    _fps = dt > 0 && dt < 300 ? (sent - _sent) / dt : -1;
                    _utc = now;
                    _sent = sent;
                }
                return _fps;
            }
        }
        static readonly SendRate WebRate = new SendRate(1);     // two browsers asking at once share one rate

        /// <summary>I/O worker, once a second: bring panel and API in line with the settings. With both off
        /// this is one comparison.</summary>
        static void WebPanelStep(Config cfg)
        {
            bool panel = cfg.WebPanel, api = cfg.Api;
            if (!api && !cfg.Mqtt && _apiPaused) _apiPaused = false;     // nobody could end the pause any more
            if (!panel && !api && _web == null) { if (_webError.Length > 0) _webError = ""; return; }
            string error = panel && !UserSettings.IsPin(cfg.WebPin) ? "No PIN set."
                         : api && !UserSettings.IsToken(cfg.ApiToken) ? "No valid API token set." : "";
            // each of the two runs without the other when only one is set up properly
            string pin = panel && UserSettings.IsPin(cfg.WebPin) ? cfg.WebPin : null;
            string token = api && UserSettings.IsToken(cfg.ApiToken) ? cfg.ApiToken : null;
            int port = cfg.WebPort;
            bool same = port == _webPort && pin == _webPin;
            if (_web != null && (!same || (pin == null && token == null)))
            {
                _web.Stop();
                _web = null;
                _webUrl = "";
                _webRetryUtc = DateTime.MinValue;
                L("web panel / API stopped");
            }
            if (pin == null && token == null) { _webError = error; return; }
            if (_web != null && token != _webToken)
            {
                _web.SetApi(NewApi(token));
                _webToken = token;
                L("API " + (token == null ? "stopped" : "started"));
            }
            if (_web == null)
            {
                if (same && DateTime.UtcNow < _webRetryUtc) return;
                _webPin = pin; _webToken = token; _webPort = port;
                try
                {
                    _webSettings = new WebSettings(LinkDir, System.IO.Path.Combine(LinkDir, UserSettings.DefaultsFileName), WebStatus);
                    _web = WebPanel.Start(port, pin, _webSettings, L, NewApi(token));
                    L((pin == null ? "API" : token == null ? "web panel" : "web panel and API") + " started on port " + port);
                }
                catch (Exception e)
                {
                    string err = "Port " + port + " cannot be opened: " + e.Message;
                    if (err != _webError) L("web panel / API: " + e.GetType().Name + ": " + err);
                    _webError = err;
                    _webRetryUtc = DateTime.UtcNow.AddMilliseconds(WebRetryMs);
                    return;
                }
            }
            _webError = error;
            // only while someone looks at it: the address can change with the router's DHCP
            if (_uiAppOpen) _webUrl = OwnUrl(cfg);
        }

        static WebApi NewApi(string token)
        {
            return token == null ? null : new WebApi(token, _webSettings, WebStatus, on => _apiPaused = on, L);
        }

        static string OwnUrl(Config cfg)
        {
            string ip = OwnAddress(cfg.WledIp);
            return ip == null ? "" : "http://" + ip + ":" + cfg.WebPort;
        }

        /// <summary>The TV's address in the network the strip is in.</summary>
        static string OwnAddress(string wledIp)
        {
            IPAddress a = WledSearch.Route(wledIp);
            return a == null ? null : a.ToString();
        }

        // ---------------------------------------------------------------- the WLED's address (see WledWatch)

        static volatile WledWatch _watch;

        static bool WledMissing { get { WledWatch w = _watch; return w != null && w.Missing; } }

        /// <summary>I/O worker, once a second.</summary>
        static void WatchStep(string beat)
        {
            if (_watch == null)
                _watch = WledWatch.Start(new WledWatch.Options
                {
                    Ip = () => _cfg.WledIp ?? "",
                    Active = () => !_powerOff && _cfg.OutputEnabled && !_apiPaused,
                    Store = ip =>
                    {
                        // settings.json, where the I/O worker sees it like a change in the Settings app
                        var m = new TizenAmbilight.Settings.SettingsModel(LinkDir, System.IO.Path.Combine(LinkDir, UserSettings.DefaultsFileName));
                        return m.SetString(m.Find("wledIp"), ip);
                    },
                    File = System.IO.Path.Combine(LinkDir, "wled-device.json"),
                    Log = L,
                });
            if (beat != null && beat.StartsWith(UserSettings.HeartbeatFind, StringComparison.Ordinal)) _watch.Ask(beat);
        }

        // ---------------------------------------------------------------- MQTT (see MqttBridge)

        static MqttBridge _mqtt;                    // I/O worker only
        static volatile string _mqttProblem = "";

        /// <summary>For the row Connection. Render loop and web panel thread; a reference read is atomic.</summary>
        static string MqttStateText { get { MqttBridge b = _mqtt; return b != null ? b.State : _mqttProblem; } }

        /// <summary>I/O worker, once a second: connect, disconnect or connect anew after a change.</summary>
        static void MqttStep(Config cfg)
        {
            if (!cfg.Mqtt && _mqtt == null) { if (_mqttProblem.Length > 0) _mqttProblem = ""; return; }
            var o = new MqttBridge.Options { Host = cfg.MqttHost, Port = cfg.MqttPort, User = cfg.MqttUser, Password = cfg.MqttPassword, Id = cfg.MqttId };
            if (_mqtt != null)
            {
                if (cfg.Mqtt && o.Same(_mqtt.Config)) return;
                _mqtt.Stop();
                if (!_mqtt.Done) return;            // look again in a second
                _mqtt = null;
                if (!cfg.Mqtt) return;
            }
            _mqttProblem = MqttBridge.Problem(o);
            if (_mqttProblem.Length > 0) return;
            var rate = new SendRate(10);
            var settings = new WebSettings(LinkDir, System.IO.Path.Combine(LinkDir, UserSettings.DefaultsFileName), null);
            _mqtt = MqttBridge.Start(o, settings, () => LiveStatus(rate), on => _apiPaused = on, L);
        }

        // ----------------------------------------------------------------

        static Dictionary<string, object> WebStatus() { return LiveStatus(WebRate); }

        /// <summary>The same values status.json holds. Called by the web panel's thread, only while a logged-in page or
        /// the API asks, and by the MQTT thread while it is connected.</summary>
        static Dictionary<string, object> LiveStatus(SendRate rate)
        {
            Config cfg = _cfg;
            Stats st = _webStats;
            DateTime now = DateTime.UtcNow;
            double fps = rate.Next(st, now);
            if (_webUrl.Length == 0) _webUrl = OwnUrl(cfg);
            var d = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "version", Version },
                { "power", st.PowerState ?? "" },
                { "output_enabled", cfg.OutputEnabled },
                { "wled_configured", cfg.HasWled },
                { "wled_ip", cfg.WledIp ?? "" },
                { "send_error", st.LastSendErr ?? "" },
                { "paused", Paused },
                { "backend", st.BackendActive ?? "" },
                { "web_url", _webUrl },
                { "settle_auto", SettleUiText() },
                { "mqtt_state", MqttStateText },
                { "last_stop", LastStopText },
                { "wled_missing", WledMissing },
                { "app_mb", _life == null ? -1L : _life.AppMb },
                { "free_mb", _life == null ? -1L : _life.FreeMb },
            };
            if (fps >= 0) d["send_fps"] = fps;
            return d;
        }
    }
}
