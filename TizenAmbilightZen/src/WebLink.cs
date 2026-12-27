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

        // web panel thread only
        static long _webSendOk;
        static double _webFps = -1;
        static DateTime _webFpsUtc = DateTime.MinValue;

        /// <summary>I/O worker, once a second: bring panel and API in line with the settings. With both off
        /// this is one comparison.</summary>
        static void WebPanelStep(Config cfg)
        {
            bool panel = cfg.WebPanel, api = cfg.Api;
            if (!api && _apiPaused) _apiPaused = false;     // nobody could end the pause any more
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

        /// <summary>The TV's address in the network the strip is in. Connecting a UDP socket only picks the
        /// route; it sends nothing.</summary>
        static string OwnAddress(string wledIp)
        {
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect(IPAddress.Parse(UserSettings.IsIPv4(wledIp) ? wledIp : "192.0.2.1"), 9);
                    return ((IPEndPoint)s.LocalEndPoint).Address.ToString();
                }
            }
            catch { return null; }
        }

        /// <summary>The same values status.json holds. Web panel thread, only while a logged-in page or the API asks.</summary>
        static Dictionary<string, object> WebStatus()
        {
            Config cfg = _cfg;
            Stats st = _webStats;
            DateTime now = DateTime.UtcNow;
            double dt = (now - _webFpsUtc).TotalSeconds;
            if (dt < 0 || dt > 1)                   // two browsers asking at once share one rate
            {
                long sent = System.Threading.Interlocked.Read(ref st.SendOk);
                _webFps = dt > 0 && dt < 300 ? (sent - _webSendOk) / dt : -1;     // a rate needs two requests; Home Assistant asks every 30 s
                _webFpsUtc = now;
                _webSendOk = sent;
            }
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
            };
            if (_webFps >= 0) d["send_fps"] = _webFps;
            return d;
        }
    }
}
