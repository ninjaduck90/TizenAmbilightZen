using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace TizenAmbilight
{
    /// <summary>
    /// The optional web panel: a small page for a phone or PC in the home network, behind a PIN.
    /// It shows and changes the same settings as the Settings app (<see cref="WebSettings"/>).
    /// The same thread serves the local API (<see cref="WebApi"/>); each can be on without the other.
    ///
    /// It must never cost the light anything, which decides how it is built:
    /// <list type="bullet">
    /// <item>Off (the default) means no object, no thread and no socket.</item>
    /// <item>On, ONE thread of its own sleeps in accept(). It uses no timer and no thread pool, and the
    /// render loop and the sampler never call into it or wait for it.</item>
    /// <item>The thread runs at a low Linux priority, so the scheduler prefers the light.</item>
    /// <item>One connection at a time, with a pause after each: a flood of requests cannot use more than
    /// a fixed, small amount of work per second.</item>
    /// </list>
    ///
    /// No Tizen dependency; the harness runs it against real sockets.
    /// </summary>
    public sealed class WebPanel
    {
        public const int DefaultPort = 8790;
        const int MaxRequest = 8192;            // cookies of other pages on the TV's address come along
        const int FirstByteMs = 1000;           // browsers open spare connections and send nothing on them
        const int RequestMs = 3000;             // whole request, so a slow sender cannot hold the thread
        const int PauseMs = 40;                 // after every connection: at most 25 a second
        const int MaxSessions = 8, SessionIdleHours = 12;
        const int FreeTries = 5;                // wrong PINs before the login is locked
        const int LockBaseSec = 60, LockMaxSec = 900;
        const string CookieName = "ambzen";

        readonly string _pin;                   // null = the page is off, only the API answers
        volatile WebApi _api;                   // null = the API is off
        readonly WebSettings _settings;         // used on this panel's thread only, except Beat
        readonly Action<string> _log;
        readonly byte[] _buf = new byte[MaxRequest];
        readonly List<string> _sessions = new List<string>();       // least recently used first
        readonly Dictionary<string, DateTime> _lastUse = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        Socket _listener;
        volatile bool _stop;
        int _wrong, _locks;
        DateTime _lockedUntilUtc = DateTime.MinValue;

        /// <summary>The port really listened on (the harness asks for port 0).</summary>
        public int Port { get; private set; }

        WebPanel(string pin, WebSettings settings, WebApi api, Action<string> log)
        {
            _pin = pin; _api = api; _settings = settings; _log = log;
        }

        /// <summary>Open the port and start the thread. Throws when the port is taken or refused.</summary>
        public static WebPanel Start(int port, string pin, WebSettings settings, Action<string> log, WebApi api = null)
        {
            if (pin == null ? api == null : !UserSettings.IsPin(pin)) throw new ArgumentException("no valid PIN");
            var w = new WebPanel(pin, settings, api, log);
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                s.Bind(new IPEndPoint(IPAddress.Any, port));
                s.Listen(8);
            }
            catch { s.Dispose(); throw; }
            w._listener = s;
            w.Port = ((IPEndPoint)s.LocalEndPoint).Port;
            var t = new Thread(w.Loop, 1024 * 1024);
            t.IsBackground = true;
            t.Name = "web";
            t.Start();
            return w;
        }

        /// <summary>Switch the API on, off or to a new token without closing the port, which would log every
        /// browser out.</summary>
        public void SetApi(WebApi api) { _api = api; }

        public void Stop()
        {
            _stop = true;
            try { _listener.Dispose(); } catch { }      // wakes the blocked accept
        }

        [DllImport("libc", EntryPoint = "setpriority")]
        static extern int SetPriority(int which, int who, int prio);

        void Loop()
        {
            // .NET thread priorities do nothing on Linux. PRIO_PROCESS with id 0 is the calling thread there.
            try { SetPriority(0, 0, 10); } catch { }
            while (!_stop)
            {
                try
                {
                    using (Socket c = _listener.Accept())
                    {
                        try { Serve(c); }
                        catch (SocketException) { }     // the browser went away or sent nothing
                    }
                }
                catch (Exception e)
                {
                    if (_stop) return;
                    _log("web panel: " + e.GetType().Name + ": " + e.Message);
                    Thread.Sleep(1000);
                }
                Thread.Sleep(PauseMs);
            }
        }

        // ================================================================ one request

        void Serve(Socket c)
        {
            var peer = c.RemoteEndPoint as IPEndPoint;
            if (peer == null || !IsLocalNetwork(peer.Address)) return;
            c.NoDelay = true;
            c.SendTimeout = 2000;
            int bodyAt;
            int n = ReadRequest(c, out bodyAt);
            if (n <= 0) return;

            string head = Encoding.ASCII.GetString(_buf, 0, bodyAt);
            string body = Encoding.ASCII.GetString(_buf, bodyAt, n - bodyAt);
            string line = head.Substring(0, head.IndexOf('\r'));
            string[] p = line.Split(' ');
            if (p.Length != 3) { Send(c, "400 Bad Request", "text/plain", "Bad request", null); return; }
            string method = p[0], path = p[1];

            // The API needs its token on every request, which no web page elsewhere can add. So it needs none of the
            // checks below, and may be called by the TV's name.
            WebApi api = _api;
            if (api != null && path.StartsWith(WebApi.Prefix, StringComparison.Ordinal))
            {
                string status, answer = api.Handle(method, path, Header(head, "Authorization"), body, out status);
                Send(c, status, "application/json", answer, null);
                return;
            }
            if (_pin == null) { Send(c, "404 Not Found", "text/plain", "Not found", null); return; }

            // Only the bare address is accepted as host: a web page elsewhere that points its own name at the
            // TV (DNS rebinding) cannot read anything through the visitor's browser.
            if (!IsAddressHost(Header(head, "Host")))
            { Send(c, "403 Forbidden", "text/plain", "Open this page by the TV's IP address.", null); return; }

            string session = Session(Header(head, "Cookie"));
            if (method == "GET" && path == "/") { Send(c, "200 OK", "text/html", session != null ? WebPages.Panel : LoginPage(""), null); return; }
            if (method == "POST" && path == "/login") { Login(c, body); return; }

            // Everything below shows or changes something: never without a login.
            if (session == null) { Send(c, "401 Unauthorized", "text/plain", "Log in first", null); return; }
            if (method == "GET" && path == "/menu.json") Send(c, "200 OK", "application/json", _settings.Menu(), null);
            else if (method == "GET" && path == "/values.json") Send(c, "200 OK", "application/json", _settings.Values(), null);
            else if (method == "GET" && path == "/status.json") Send(c, "200 OK", "application/json", _settings.Status(DateTime.UtcNow), null);
            else if (method == "POST" && (path == "/set" || path == "/logout"))
            {
                // Another web page can make the visitor's browser send a form here, but not with a header of its
                // own. This stands beside the SameSite cookie, which such a request does not carry either.
                if (Header(head, "X-Panel") != "1") { Send(c, "403 Forbidden", "text/plain", "Not from this page", null); return; }
                if (path == "/logout")
                {
                    _sessions.Remove(session); _lastUse.Remove(session);
                    Send(c, "200 OK", "text/plain", "", null);
                    return;
                }
                string err = _settings.Set(Field(body, "key"), Field(body, "value"));
                if (err == null) Send(c, "200 OK", "application/json", _settings.Values(), null);
                else Send(c, "400 Bad Request", "text/plain", err, null);
            }
            else Send(c, "404 Not Found", "text/plain", "Not found", null);
        }

        static string Field(string body, string name)
        {
            foreach (string part in body.Split('&'))
                if (part.StartsWith(name + "=", StringComparison.Ordinal))
                    return Uri.UnescapeDataString(part.Substring(name.Length + 1).Replace('+', ' '));
            return "";
        }

        /// <summary>Read headers and body into the buffer. 0 = nothing usable came in time.</summary>
        int ReadRequest(Socket c, out int bodyAt)
        {
            bodyAt = 0;
            int n = 0, need = -1;
            int t0 = Environment.TickCount;
            while (true)
            {
                int left = (n == 0 ? FirstByteMs : RequestMs) - unchecked(Environment.TickCount - t0);
                if (left <= 0 || n == _buf.Length) return 0;
                c.ReceiveTimeout = left;
                int from = Math.Max(0, n - 3);
                int got = c.Receive(_buf, n, _buf.Length - n, SocketFlags.None);
                if (got <= 0) return 0;
                n += got;
                if (need < 0)
                {
                    for (int i = from; i + 3 < n; i++)
                        if (_buf[i] == 13 && _buf[i + 1] == 10 && _buf[i + 2] == 13 && _buf[i + 3] == 10) { bodyAt = i + 4; break; }
                    if (bodyAt == 0) continue;
                    int len;
                    string cl = Header(Encoding.ASCII.GetString(_buf, 0, bodyAt), "Content-Length");
                    if (cl == null) len = 0;
                    else if (!int.TryParse(cl, out len) || len < 0 || len > _buf.Length - bodyAt) return 0;
                    need = bodyAt + len;
                }
                if (n >= need) return need;
            }
        }

        static string Header(string head, string name)
        {
            int i = head.IndexOf("\r\n" + name + ":", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            i += name.Length + 3;
            int e = head.IndexOf('\r', i);
            return e < 0 ? null : head.Substring(i, e - i).Trim();
        }

        void Send(Socket c, string status, string type, string body, string cookie)
        {
            byte[] b = Encoding.UTF8.GetBytes(body);
            byte[] h = Encoding.ASCII.GetBytes(
                "HTTP/1.1 " + status + "\r\nContent-Type: " + type + "; charset=utf-8\r\nContent-Length: " + b.Length +
                "\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n" +
                "Referrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; " +
                "script-src 'unsafe-inline'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'\r\n" +
                (cookie != null ? "Set-Cookie: " + CookieName + "=" + cookie + "; HttpOnly; SameSite=Strict; Path=/\r\n" : "") + "\r\n");
            var all = new byte[h.Length + b.Length];
            Buffer.BlockCopy(h, 0, all, 0, h.Length);
            Buffer.BlockCopy(b, 0, all, h.Length, b.Length);
            c.Send(all);
            c.Shutdown(SocketShutdown.Send);
        }

        // ================================================================ login

        void Login(Socket c, string body)
        {
            DateTime now = DateTime.UtcNow;
            if (now < _lockedUntilUtc)
            {
                Send(c, "429 Too Many Requests", "text/html",
                     LoginPage("Too many wrong PINs. Try again in " + (int)Math.Ceiling((_lockedUntilUtc - now).TotalSeconds) + " s."), null);
                return;
            }
            string pin = body.StartsWith("pin=", StringComparison.Ordinal) ? body.Substring(4) : "";
            if (!SameText(pin, _pin))
            {
                if (++_wrong >= FreeTries)
                {
                    int sec = Math.Min(LockMaxSec, LockBaseSec << Math.Min(_locks, 4));
                    _locks++; _wrong = 0;
                    _lockedUntilUtc = now.AddSeconds(sec);
                    _log("web panel: " + FreeTries + " wrong PINs, login locked for " + sec + " s");
                }
                Send(c, "403 Forbidden", "text/html", LoginPage("Wrong PIN."), null);
                return;
            }
            _wrong = 0; _locks = 0;
            var r = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(r);
            string id = BitConverter.ToString(r).Replace("-", "");
            if (_sessions.Count >= MaxSessions) { _lastUse.Remove(_sessions[0]); _sessions.RemoveAt(0); }
            _sessions.Add(id);
            _lastUse[id] = now;
            Send(c, "200 OK", "text/html", WebPages.LoggedIn, id);
        }

        static string LoginPage(string message) { return WebPages.Login.Replace("<!--MSG-->", message); }

        /// <summary>Compare a secret without telling by the time taken how much of it was right.</summary>
        public static bool SameText(string s, string secret)
        {
            if (s.Length != secret.Length) return false;
            int d = 0;
            for (int i = 0; i < s.Length; i++) d |= s[i] ^ secret[i];
            return d == 0;
        }

        /// <summary>The visitor's valid session id, or null.</summary>
        string Session(string cookies)
        {
            if (cookies == null) return null;
            DateTime now = DateTime.UtcNow;
            foreach (string part in cookies.Split(';'))
            {
                string t = part.Trim();
                if (!t.StartsWith(CookieName + "=", StringComparison.Ordinal)) continue;
                string id = t.Substring(CookieName.Length + 1);
                DateTime used;
                if (!_lastUse.TryGetValue(id, out used)) continue;
                _sessions.Remove(id);
                if ((now - used).TotalHours > SessionIdleHours) { _lastUse.Remove(id); continue; }
                _sessions.Add(id);
                _lastUse[id] = now;
                return id;
            }
            return null;
        }

        // ================================================================ checks

        /// <summary>Private, link-local and loopback IPv4 addresses. A port opened to the internet by
        /// mistake gets no answer.</summary>
        public static bool IsLocalNetwork(IPAddress a)
        {
            byte[] b = a.GetAddressBytes();
            if (b.Length != 4) return false;
            return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                   (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        }

        static bool IsAddressHost(string host)
        {
            if (host == null) return false;
            int colon = host.IndexOf(':');
            return UserSettings.IsIPv4(colon < 0 ? host : host.Substring(0, colon));
        }
    }
}
