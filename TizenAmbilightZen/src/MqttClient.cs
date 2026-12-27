using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TizenAmbilight
{
    /// <summary>What went wrong with the broker, in words for the Settings app.</summary>
    public sealed class MqttException : Exception
    {
        /// <summary>The broker turned us away: asking again soon will not help.</summary>
        public readonly bool Refused;
        public MqttException(string message, bool refused = false) : base(message) { Refused = refused; }
    }

    /// <summary>
    /// The part of MQTT 3.1.1 that <see cref="MqttBridge"/> needs, first-party like everything else here:
    /// one connection, clean session, QoS 0, plain TCP. Every call blocks and is made by one thread; there is
    /// no timer, no thread pool and no callback from elsewhere. Knows nothing about settings.
    /// </summary>
    public sealed class MqttClient : IDisposable
    {
        const int IoMs = 5000;                  // a send or the rest of a packet may take this long
        const int PingAfterMs = 20000, PingAnswerMs = 8000;
        public const int KeepAliveSec = 30;     // the broker reports us gone after 45 s of silence
        const int MaxPacket = 2048;             // longer ones are skipped: no command is that long

        readonly Socket _s;
        readonly byte[] _buf = new byte[MaxPacket];
        long _lastSend, _pingSent;              // Environment.TickCount64; _pingSent 0 = none under way
        DateTime _lastWall = DateTime.UtcNow;

        public delegate void MessageHandler(string topic, string payload, bool retained);

        MqttClient(Socket s) { _s = s; }

        /// <summary>Connect and log in. Throws <see cref="MqttException"/> with the reason.</summary>
        /// <param name="willTopic">The broker publishes <paramref name="willPayload"/> there, retained, when
        /// this connection breaks.</param>
        public static MqttClient Connect(IPAddress host, int port, string clientId, string user, string password,
                                         string willTopic, string willPayload)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            var c = new MqttClient(s);
            try
            {
                s.Blocking = false;
                try { s.Connect(new IPEndPoint(host, port)); }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock || e.SocketErrorCode == SocketError.InProgress) { }
                if (!s.Poll(IoMs * 1000, SelectMode.SelectWrite)) throw new MqttException("No answer from " + host + ":" + port + ".");
                int err = (int)s.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Error);
                if (err != 0) throw new SocketException(err);
                s.Blocking = true;
                s.NoDelay = true;
                s.SendTimeout = IoMs;
                s.ReceiveTimeout = IoMs;

                bool login = !string.IsNullOrEmpty(user);
                var b = new List<byte>();
                AddText(b, "MQTT");
                b.Add(4);                                                       // protocol 3.1.1
                b.Add((byte)(0x02 | 0x04 | 0x20 | (login ? 0x80 | 0x40 : 0)));   // clean session, will, will retained
                b.Add(0); b.Add(KeepAliveSec);
                AddText(b, clientId); AddText(b, willTopic); AddText(b, willPayload);
                if (login) { AddText(b, user); AddText(b, password ?? ""); }
                c.Send(0x10, b.ToArray());

                int type, n = c.Read(out type);
                if (type >> 4 != 2 || n != 2) throw new MqttException("Something else than an MQTT broker answers there.");
                switch (c._buf[1])
                {
                    case 0: return c;
                    case 4:
                    case 5: throw new MqttException("The broker refuses the user name or password.", true);
                    default: throw new MqttException("The broker refuses the connection (code " + c._buf[1] + ").", true);
                }
            }
            catch (Exception e)
            {
                s.Dispose();
                if (e is MqttException) throw;
                if (e is SocketException)
                    throw new MqttException(((SocketException)e).SocketErrorCode == SocketError.ConnectionRefused
                        ? "Nothing listens on " + host + ":" + port + ". Is the broker running?"
                        : "Cannot reach " + host + ":" + port + ": " + e.Message);
                if (e is IOException) throw new MqttException("The broker closed the connection.");
                throw;
            }
        }

        /// <summary>Ask for one topic filter. The broker's answer is checked in <see cref="Wait"/>.</summary>
        public void Subscribe(string filter)
        {
            var b = new List<byte> { 0, 1 };
            AddText(b, filter);
            b.Add(0);
            Send(0x82, b.ToArray());
        }

        public void Publish(string topic, string payload, bool retain)
        {
            byte[] p = Encoding.UTF8.GetBytes(payload);
            var b = new List<byte>(p.Length + topic.Length + 2);
            AddText(b, topic);
            b.AddRange(p);
            Send(retain ? 0x31 : 0x30, b.ToArray());
        }

        /// <summary>Sleep in the socket for up to <paramref name="ms"/>, hand over at most one message and keep
        /// the connection alive. Returns true when a packet came, so the caller can ask for more with 0 ms.
        /// Throws when the connection is gone.</summary>
        public bool Wait(int ms, MessageHandler onMessage)
        {
            bool ready = _s.Poll(ms * 1000, SelectMode.SelectRead);
            long now = Environment.TickCount64;
            DateTime wall = DateTime.UtcNow;
            // The TV slept: its clock jumped but the tick count stood still. The broker has given us up by then,
            // so find out now and not after the usual silence.
            bool slept = (wall - _lastWall).TotalMilliseconds > ms + 5000;
            _lastWall = wall;
            if (ready)
            {
                int type, n = Read(out type);
                Handle(type, n, onMessage);
            }
            if (_pingSent != 0 && now - _pingSent > PingAnswerMs) throw new IOException("no answer");
            if (_pingSent == 0 && (slept || now - _lastSend >= PingAfterMs))
            {
                Send(0xC0, new byte[0]);
                _pingSent = now;
            }
            return ready;
        }

        void Handle(int type, int n, MessageHandler onMessage)
        {
            if (type >> 4 == 13) _pingSent = 0;
            else if (type >> 4 == 9 && n == 3 && _buf[2] >= 0x80)
                throw new MqttException("The broker does not let this user read its topics.", true);
            else if (type >> 4 == 3 && n >= 2)
            {
                int len = _buf[0] << 8 | _buf[1], at = 2 + len + ((type & 6) != 0 ? 2 : 0);
                if (at > n) throw new IOException("bad packet");
                onMessage(Encoding.UTF8.GetString(_buf, 2, len), Encoding.UTF8.GetString(_buf, at, n - at), (type & 1) != 0);
            }
        }

        /// <summary>Say goodbye, so that the broker does not publish the will.</summary>
        public void Disconnect()
        {
            Send(0xE0, new byte[0]);
            _s.Shutdown(SocketShutdown.Send);
        }

        public void Dispose() { _s.Dispose(); }

        // ================================================================ packets

        static void AddText(List<byte> b, string s)
        {
            byte[] t = Encoding.UTF8.GetBytes(s);
            b.Add((byte)(t.Length >> 8)); b.Add((byte)t.Length);
            b.AddRange(t);
        }

        void Send(int type, byte[] body)
        {
            var b = new List<byte>(body.Length + 5) { (byte)type };
            int n = body.Length;
            do { b.Add((byte)(n % 128 | (n >= 128 ? 128 : 0))); n /= 128; } while (n > 0);
            b.AddRange(body);
            byte[] all = b.ToArray();
            for (int at = 0; at < all.Length;) at += _s.Send(all, at, all.Length - at, SocketFlags.None);
            _lastSend = Environment.TickCount64;
        }

        /// <summary>Read one packet into the buffer and return its length. One that does not fit is read past
        /// and comes back as type 0.</summary>
        int Read(out int type)
        {
            Fill(1);
            type = _buf[0];
            int n = 0;
            for (int shift = 0; ; shift += 7)
            {
                if (shift > 21) throw new IOException("bad length");
                Fill(1);
                n |= (_buf[0] & 127) << shift;
                if (_buf[0] < 128) break;
            }
            if (n <= MaxPacket) { Fill(n); return n; }
            type = 0;
            for (int left = n; left > 0; left -= MaxPacket) Fill(Math.Min(left, MaxPacket));
            return 0;
        }

        void Fill(int n)
        {
            for (int at = 0; at < n;)
            {
                int got = _s.Receive(_buf, at, n - at, SocketFlags.None);
                if (got <= 0) throw new IOException("closed");
                at += got;
            }
        }
    }
}
