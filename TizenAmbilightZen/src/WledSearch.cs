using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace TizenAmbilight
{
    /// <summary>
    /// Finds WLED controllers. No Tizen deps, so the harness runs it.
    /// <list type="number">
    /// <item>mDNS (<c>_wled._tcp.local</c>), asked from port 5353 as a member of 224.0.0.251 and from a free port at
    /// the same time. On a Samsung S90H with WLED in another network, behind a router that passes mDNS on, only the
    /// first one was answered; the second still works where a TV service holds port 5353.</item>
    /// <item>Without mDNS: <c>/json/info</c> on every address of the TV's own network and of the stored address's.</item>
    /// </list>
    /// An mDNS answer may come from the router, so the address inside it counts, not the sender. What answers is
    /// asked for <c>/json/info</c> too before it is trusted: anyone on the network can send an mDNS answer.
    /// </summary>
    public static class WledSearch
    {
        public const string Service = "_wled._tcp.local";
        const int Port = 5353, HttpPort = 80;
        const int Rounds = 3, RoundMs = 1300;           // responders repeat a group answer only after 1 s
        static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");

        public sealed class Device
        {
            public string Name = "", Mac = "";          // Mac: the id that stays when the address changes
            public string Ip = "", Sender = "";
            public bool Answers;                        // /json/info came from that address
        }

        /// <summary>Everything found, for the list in the Settings app. <paramref name="progress"/> gets what is known so
        /// far. About 10 s.</summary>
        public static List<Device> All(string storedIp, Action<List<Device>> progress)
        {
            List<IPAddress> own = OwnAddresses(storedIp);
            var all = new List<Device>();
            Mdns(own, null, d =>
            {
                Merge(all, Checked(d));
                progress(all);
            });
            foreach (Device d in Scan(own, storedIp)) Merge(all, d);
            return all;
        }

        /// <summary>The WLED with that id, confirmed at its address, or null.</summary>
        public static Device ById(string id, string storedIp, bool scan)
        {
            List<IPAddress> own = OwnAddresses(storedIp);
            Device hit = null;
            Mdns(own, () => hit != null, d =>
            {
                if (d.Mac.Length > 0 && !Same(d.Mac, id)) return;
                d = Checked(d);
                if (d.Answers && Same(d.Mac, id)) hit = d;
            });
            if (hit == null && scan) hit = Scan(own, storedIp).Find(d => Same(d.Mac, id));
            return hit;
        }

        public static bool Same(string a, string b) { return a.Length > 0 && a.Equals(b, StringComparison.OrdinalIgnoreCase); }

        static void Merge(List<Device> all, Device d)
        {
            if (!all.Exists(x => x.Ip == d.Ip || Same(x.Mac, d.Mac))) all.Add(d);
        }

        /// <summary>Ask the device itself: its own id counts.</summary>
        static Device Checked(Device d)
        {
            Device i = Ask(d.Ip);
            if (i != null) { d.Answers = true; d.Mac = i.Mac; }
            return d;
        }

        // ================================================================ one address

        /// <summary>The WLED at that address, or null. At most about 4 s.</summary>
        public static Device Ask(string ip)
        {
            try
            {
                using (Socket s = Connect(ip))
                    return s == null ? null : Info(Get(s, IPAddress.Parse(ip)), ip);
            }
            catch (SocketException) { return null; }
        }

        /// <summary>Something accepts connections there. Costs a WLED next to nothing.</summary>
        public static bool Reachable(string ip)
        {
            try { using (Socket s = Connect(ip)) return s != null; }
            catch (SocketException) { return false; }
        }

        static Socket Connect(string ip)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { Blocking = false };
            try
            {
                try { s.Connect(new IPEndPoint(IPAddress.Parse(ip), HttpPort)); }
                catch (SocketException e)
                {
                    if (e.SocketErrorCode != SocketError.WouldBlock && e.SocketErrorCode != SocketError.InProgress) throw;
                }
                var ready = new List<Socket> { s };
                var failed = new List<Socket> { s };
                Socket.Select(null, ready, failed, 1500 * 1000);
                if (ready.Count + failed.Count > 0 && (int)s.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Error) == 0) return s;
            }
            catch { s.Dispose(); throw; }
            s.Dispose();
            return null;
        }

        static string Get(Socket s, IPAddress ip)
        {
            s.Blocking = true;
            s.SendTimeout = 1000;
            s.Send(Encoding.ASCII.GetBytes("GET /json/info HTTP/1.0\r\nHost: " + ip + "\r\nConnection: close\r\n\r\n"));
            var sw = Stopwatch.StartNew();
            var buf = new byte[16384];
            int n = 0;
            long left;
            while (n < buf.Length && (left = ScanReadMs - sw.ElapsedMilliseconds) > 0)
            {
                s.ReceiveTimeout = (int)Math.Max(1, left);
                int got;
                try { got = s.Receive(buf, n, buf.Length - n, SocketFlags.None); }
                catch (SocketException) { break; }      // what came so far may be enough
                if (got <= 0) break;
                n += got;
            }
            return Encoding.UTF8.GetString(buf, 0, n);
        }

        /// <summary>The WLED behind an answer to /json/info, or null. Firmware of other makers may carry another brand
        /// name, so WLED's own field names count too.</summary>
        public static Device Info(string answer, string ip)
        {
            if (answer == null || PowerStateProbe.ExtractStringValue(answer, "ver") == null) return null;
            if (PowerStateProbe.ExtractStringValue(answer, "brand") != "WLED" &&
                !(answer.Contains("\"udpport\"") && answer.Contains("\"leds\""))) return null;
            return new Device
            {
                Name = Clean(PowerStateProbe.ExtractStringValue(answer, "name") ?? "WLED"),
                Mac = Clean(PowerStateProbe.ExtractStringValue(answer, "mac") ?? ""), Ip = ip, Sender = ip, Answers = true,
            };
        }

        // ================================================================ every address

        // One address after the other, 5 ms apart, so a Wi-Fi is not flooded. Linux repeats a lost "who has this address"
        // after 1 and 2 s: a shorter wait misses a WLED whose first answer got lost.
        const int ScanGapMs = 5, ScanConnectMs = 3200, ScanReadMs = 2500;

        /// <summary>A network larger than 256 addresses is searched only around the address known in it, and only private
        /// networks are.</summary>
        static List<Device> Scan(List<IPAddress> own, string storedIp)
        {
            var todo = new List<IPAddress>();
            foreach (IPAddress me in own)
                foreach (IPAddress a in Neighbours(me, MaskOf(me)))
                    if (!own.Contains(a) && !todo.Contains(a)) todo.Add(a);
            // the strip may be in a network of its own (IoT)
            if (UserSettings.IsIPv4(storedIp))
            {
                IPAddress st = IPAddress.Parse(storedIp);
                if (!todo.Contains(st))
                {
                    List<IPAddress> there = Neighbours(st, IPAddress.Parse("255.255.255.0"));
                    if (there.Count > 0) there.Add(st);
                    foreach (IPAddress a in there) if (!own.Contains(a) && !todo.Contains(a)) todo.Add(a);
                }
            }
            var found = new List<Device>();
            Sweep(todo, HttpPort, found);
            return found;
        }

        static void Sweep(List<IPAddress> ips, int port, List<Device> found)
        {
            var wait = new Dictionary<Socket, IPAddress>();
            var open = new List<KeyValuePair<Socket, IPAddress>>();
            try
            {
                foreach (IPAddress ip in ips)
                {
                    System.Threading.Thread.Sleep(ScanGapMs);
                    var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { Blocking = false };
                    wait[s] = ip;
                    try { s.Connect(new IPEndPoint(ip, port)); }
                    catch (SocketException e)
                    {
                        if (e.SocketErrorCode == SocketError.WouldBlock || e.SocketErrorCode == SocketError.InProgress) continue;
                        wait.Remove(s);
                        s.Dispose();
                    }
                }
                var sw = Stopwatch.StartNew();
                long left;
                while (wait.Count > 0 && (left = ScanConnectMs - sw.ElapsedMilliseconds) > 0)
                {
                    var ready = new List<Socket>(wait.Keys);
                    var failed = new List<Socket>(wait.Keys);
                    Socket.Select(null, ready, failed, (int)left * 1000);
                    foreach (Socket s in failed) if (!ready.Contains(s)) ready.Add(s);
                    foreach (Socket s in ready)
                    {
                        IPAddress ip = wait[s];
                        wait.Remove(s);
                        if ((int)s.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Error) == 0)
                            open.Add(new KeyValuePair<Socket, IPAddress>(s, ip));
                        else s.Dispose();
                    }
                }
                foreach (var kv in open)
                {
                    Device d = null;
                    try { d = Info(Get(kv.Key, kv.Value), kv.Value.ToString()); }
                    catch (SocketException) { }
                    if (d != null) found.Add(d);
                }
            }
            finally
            {
                foreach (Socket s in wait.Keys) s.Dispose();
                foreach (var kv in open) kv.Key.Dispose();
            }
        }

        /// <summary>The addresses of a private network, without its first and last one.</summary>
        public static List<IPAddress> Neighbours(IPAddress me, IPAddress mask)
        {
            var l = new List<IPAddress>();
            byte[] b = me.GetAddressBytes(), k = mask.GetAddressBytes();
            if (!IsHome(me)) return l;
            int m = k[0] == 255 && k[1] == 255 && k[2] == 255 ? k[3] : 0;
            int first = b[3] & m, last = first | (255 & ~m);
            for (int i = first + 1; i < last; i++)
                if (i != b[3]) l.Add(new IPAddress(new[] { b[0], b[1], b[2], (byte)i }));
            return l;
        }

        static IPAddress MaskOf(IPAddress me)
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                    foreach (var u in ni.GetIPProperties().UnicastAddresses)
                        if (u.Address.Equals(me) && u.IPv4Mask != null && !u.IPv4Mask.Equals(IPAddress.Any)) return u.IPv4Mask;
            }
            catch { }
            return IPAddress.Parse("255.255.255.0");
        }

        /// <summary>The ranges home networks use. The light is never sent anywhere else by a search.</summary>
        public static bool IsHome(IPAddress a)
        {
            byte[] b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168);
        }

        // ================================================================ mDNS

        /// <summary>Calls <paramref name="found"/> once for each WLED that answers.</summary>
        static void Mdns(List<IPAddress> own, Func<bool> enough, Action<Device> found)
        {
            var socks = new Dictionary<Socket, byte[]>();
            try
            {
                foreach (IPAddress me in own)
                    foreach (bool group in new[] { true, false })
                        try { socks.Add(Open(me, group), Query(Service, !group)); }
                        catch (SocketException) { }     // port 5353 taken, or that interface has no multicast
                if (socks.Count == 0) return;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var target = new IPEndPoint(Group, Port);
                var buf = new byte[9000];
                for (int r = 0; r < Rounds; r++)
                {
                    foreach (var kv in socks)
                        try { kv.Key.SendTo(kv.Value, target); }
                        catch (SocketException) { }
                    var sw = Stopwatch.StartNew();
                    long left;
                    while ((left = RoundMs - sw.ElapsedMilliseconds) > 0)
                    {
                        var ready = new List<Socket>(socks.Keys);
                        Socket.Select(ready, null, null, (int)left * 1000);
                        foreach (Socket s in ready)
                        {
                            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                            int n;
                            try { n = s.ReceiveFrom(buf, ref from); }
                            catch (SocketException) { continue; }
                            List<Device> l = Parse(buf, n, ((IPEndPoint)from).Address.ToString());
                            if (l == null) continue;
                            foreach (Device d in l)
                                if (seen.Count < 32 && IsHome(IPAddress.Parse(d.Ip)) && seen.Add(d.Name + "@" + d.Ip)) found(d);
                        }
                        if (enough != null && enough()) return;
                    }
                }
            }
            finally { foreach (Socket s in socks.Keys) s.Dispose(); }
        }

        static Socket Open(IPAddress me, bool group)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                if (group)
                {
                    s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    s.Bind(new IPEndPoint(IPAddress.Any, Port));
                    s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, me));
                }
                else s.Bind(new IPEndPoint(me, 0));
                s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, me.GetAddressBytes());
                s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                return s;
            }
            catch { s.Dispose(); throw; }
        }

        public static List<IPAddress> OwnAddresses(string towards)
        {
            var l = new List<IPAddress>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus == OperationalStatus.Down || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var u in ni.GetIPProperties().UnicastAddresses)
                        if (u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address) && !l.Contains(u.Address))
                            l.Add(u.Address);
                }
            }
            catch { }
            IPAddress r = l.Count == 0 ? Route(towards) : null;
            if (r != null) l.Add(r);
            return l;
        }

        /// <summary>The TV's address towards that one. Connecting a UDP socket only picks the route; it sends nothing.</summary>
        public static IPAddress Route(string towards)
        {
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect(IPAddress.Parse(UserSettings.IsIPv4(towards) ? towards : "192.0.2.1"), 9);
                    return ((IPEndPoint)s.LocalEndPoint).Address;
                }
            }
            catch (SocketException) { return null; }
        }

        // ================================================================ DNS messages

        /// <summary>One PTR question. <paramref name="unicast"/> asks for an answer straight to the sender.</summary>
        public static byte[] Query(string name, bool unicast)
        {
            var b = new List<byte> { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (string label in name.Split('.'))
            {
                b.Add((byte)label.Length);
                b.AddRange(Encoding.ASCII.GetBytes(label));
            }
            b.AddRange(new byte[] { 0, 0, 12, (byte)(unicast ? 0x80 : 0), 1 });
            return b.ToArray();
        }

        /// <summary>The WLEDs in an answer, empty for another device's answer, null when it is no valid answer.</summary>
        public static List<Device> Parse(byte[] m, int len, string sender)
        {
            try
            {
                if (len < 12 || (m[2] & 0x80) == 0) return null;
                int p = 12, questions = U16(m, 4, len), records = U16(m, 6, len) + U16(m, 8, len) + U16(m, 10, len);
                for (int i = 0; i < questions; i++) { Name(m, ref p, len); p += 4; }
                var names = new List<string>();
                var host = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var mac = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var addr = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < records; i++)
                {
                    string name = Name(m, ref p, len);
                    int type = U16(m, p, len), size = U16(m, p + 8, len), at = p + 10;
                    p = at + size;
                    if (p > len) return null;
                    if (type == 12 && name.Equals(Service, StringComparison.OrdinalIgnoreCase))
                    {
                        string inst = Name(m, ref at, len);
                        if (!names.Contains(inst)) names.Add(inst);
                    }
                    else if (type == 33) { at += 6; host[name] = Name(m, ref at, len); }
                    else if (type == 1 && size == 4) addr[name] = m[at] + "." + m[at + 1] + "." + m[at + 2] + "." + m[at + 3];
                    else if (type == 16)
                        while (at < p)
                        {
                            int n = m[at++];
                            if (at + n > p) return null;
                            string s = Encoding.UTF8.GetString(m, at, n);
                            if (s.StartsWith("mac=", StringComparison.OrdinalIgnoreCase)) mac[name] = s.Substring(4);
                            at += n;
                        }
                }
                var found = new List<Device>();
                foreach (string inst in names)
                {
                    var d = new Device { Sender = sender, Ip = sender };
                    int cut = inst.LastIndexOf("." + Service, StringComparison.OrdinalIgnoreCase);
                    d.Name = Clean(cut > 0 ? inst.Substring(0, cut) : inst);
                    string h, a, x;
                    if (host.TryGetValue(inst, out h) && addr.TryGetValue(h, out a)) d.Ip = a;
                    if (mac.TryGetValue(inst, out x)) d.Mac = Clean(x);
                    found.Add(d);
                }
                return found;
            }
            catch (FormatException) { return null; }
        }

        static string Clean(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s) if (!char.IsControl(c) && sb.Length < 40) sb.Append(c);
            return sb.ToString();
        }

        static int U16(byte[] m, int p, int len)
        {
            if (p < 0 || p + 2 > len) throw new FormatException();
            return (m[p] << 8) | m[p + 1];
        }

        static string Name(byte[] m, ref int p, int len)
        {
            var sb = new StringBuilder();
            int q = p, jumps = 0;
            while (true)
            {
                if (q >= len) throw new FormatException();
                int n = m[q++];
                if (n == 0) break;
                if (n >= 0xC0)
                {
                    if (q >= len || ++jumps > 20) throw new FormatException();
                    int to = ((n & 0x3F) << 8) | m[q++];
                    if (jumps == 1) p = q;
                    q = to;
                    continue;
                }
                if (n > 63 || q + n > len || sb.Length > 255) throw new FormatException();
                if (sb.Length > 0) sb.Append('.');
                sb.Append(Encoding.UTF8.GetString(m, q, n));
                q += n;
            }
            if (jumps == 0) p = q;
            return sb.ToString();
        }
    }
}
