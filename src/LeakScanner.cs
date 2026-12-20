using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace IPLeakWidget
{
    public static class LeakScanner
    {
        private static readonly Random Rng = new Random();
        private static readonly object RngLock = new object();
        private static readonly HttpClient SharedHttp = CreateSharedHttpClient();

        private static HttpClient CreateSharedHttpClient()
        {
            HttpClientHandler handler = new HttpClientHandler
            {
                UseCookies = false,
                UseProxy = false, // Bypass Windows WPAD/auto-proxy lookup latency (~150-400ms saved on network transitions)
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            HttpClient client = new HttpClient(handler);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "IPLeakDesktopWidget/1.1");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
            client.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true, NoStore = true };
            client.DefaultRequestHeaders.ConnectionClose = true;
            client.Timeout = TimeSpan.FromSeconds(10);
            return client;
        }

        /// <summary>
        /// Zero-network-cost (< 0.5ms) local check for an active VPN tunnel interface (e.g. ProTUN / WireGuard / OpenVPN).
        /// Filters out Windows transition/virtualization adapters (Teredo, ISATAP, Hyper-V, VMware, Bluetooth)
        /// and requires an assigned non-APIPA IPv4 address on the tunnel interface.
        /// </summary>
        /// <summary>
        /// Checks in 0 ms (no network traffic) whether the machine has at least one UP physical
        /// Wi-Fi or Ethernet interface with a valid non-APIPA IPv4 address and default gateway.
        /// Distinguishes "Wi-Fi / Internet disconnected" from "Wi-Fi connected but VPN dropped".
        /// </summary>
        public static bool HasPhysicalInternetAdapter(out string physicalAdapterName)
        {
            physicalAdapterName = "";
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                foreach (NetworkInterface nic in nics)
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                        continue;

                    string desc = (nic.Name + " " + nic.Description).ToLowerInvariant();
                    if (IsIgnoredVirtualAdapter(desc)) continue;

                    bool isVpn = desc.Contains("protun") || desc.Contains("proton") ||
                                 desc.Contains("wireguard") || desc.Contains("wintun") ||
                                 desc.Contains("openvpn") || desc.Contains("nordlynx") ||
                                 desc.Contains("mullvad") || desc.Contains("surfshark") ||
                                 desc.Contains("eddie") || desc.Contains("tailscale") ||
                                 desc.Contains("tap-windows") || desc.Contains("vpn") ||
                                 nic.NetworkInterfaceType == NetworkInterfaceType.Ppp;
                    if (isVpn) continue;

                    if (!HasValidIpv4Address(nic)) continue;

                    IPInterfaceProperties props = nic.GetIPProperties();
                    bool hasGateway = false;
                    foreach (GatewayIPAddressInformation gw in props.GatewayAddresses)
                    {
                        if (gw.Address != null &&
                            gw.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !gw.Address.Equals(IPAddress.Any))
                        {
                            hasGateway = true;
                            break;
                        }
                    }

                    if (hasGateway)
                    {
                        physicalAdapterName = nic.Name;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static bool IsLocalVpnTunnelActive(out string adapterName)
        {
            long ignoredBytes;
            return IsLocalVpnTunnelActive(out adapterName, out ignoredBytes);
        }

        public static bool IsLocalVpnTunnelActive(out string adapterName, out long bytesReceived)
        {
            long ignoredTx;
            return IsLocalVpnTunnelActive(out adapterName, out bytesReceived, out ignoredTx);
        }

        public static bool IsLocalVpnTunnelActive(out string adapterName, out long bytesReceived, out long bytesSent)
        {
            adapterName = "";
            bytesReceived = 0;
            bytesSent = 0;
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                foreach (NetworkInterface nic in nics)
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    string desc = (nic.Name + " " + nic.Description).ToLowerInvariant();
                    if (IsIgnoredVirtualAdapter(desc)) continue;

                    bool isVpn = desc.Contains("protun") || desc.Contains("proton") ||
                                 desc.Contains("wireguard") || desc.Contains("wintun") ||
                                 desc.Contains("openvpn") || desc.Contains("nordlynx") ||
                                 desc.Contains("mullvad") || desc.Contains("surfshark") ||
                                 desc.Contains("eddie") || desc.Contains("tailscale") ||
                                 desc.Contains("tap-windows") || desc.Contains("vpn") ||
                                 nic.NetworkInterfaceType == NetworkInterfaceType.Ppp;

                    if (isVpn && HasValidIpv4Address(nic))
                    {
                        adapterName = nic.Name;
                        try
                        {
                            IPInterfaceStatistics stats = nic.GetIPStatistics();
                            bytesReceived = stats.BytesReceived;
                            bytesSent = stats.BytesSent;
                        }
                        catch { }
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool IsIgnoredVirtualAdapter(string descLower)
        {
            return descLower.Contains("teredo") ||
                   descLower.Contains("isatap") ||
                   descLower.Contains("6to4") ||
                   descLower.Contains("iphttps") ||
                   descLower.Contains("hyper-v") ||
                   descLower.Contains("vethernet") ||
                   descLower.Contains("vmware") ||
                   descLower.Contains("virtualbox") ||
                   descLower.Contains("bluetooth") ||
                   descLower.Contains("kernel debug");
        }

        private static bool HasValidIpv4Address(NetworkInterface nic)
        {
            try
            {
                foreach (UnicastIPAddressInformation uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        string ip = uni.Address.ToString();
                        if (!ip.StartsWith("127.") && !ip.StartsWith("169.254."))
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
        private static extern uint DnsFlushResolverCacheNative();

        public static void FlushOsDnsCache()
        {
            try { DnsFlushResolverCacheNative(); } catch { }
        }

        /// <summary>
        /// Ultra-low-latency parallel Anycast race ("Happy Eyeballs" style):
        /// Fires zero-DNS IPv4-literal TLS probes (1.1.1.1 & 1.0.0.1 local edge) alongside ipv4.ipleak.net
        /// simultaneously, returning the very first valid response in ~80-220ms instead of waiting ~850ms
        /// for cross-Atlantic DNS + TLS round-trips.
        /// </summary>
        public static async Task<IpDetails> QuickCheckIpv4Async()
        {
            List<Task<IpDetails>> race = new List<Task<IpDetails>>
            {
                FetchSingleCloudflareTraceAsync("https://1.1.1.1/cdn-cgi/trace", 2200),
                FetchSingleCloudflareTraceAsync("https://1.0.0.1/cdn-cgi/trace", 2200),
                FetchIpLeakJsonAsync("https://ipv4.ipleak.net/json/", 3200)
            };

            while (race.Count > 0)
            {
                Task<IpDetails> winner = await Task.WhenAny(race).ConfigureAwait(false);
                race.Remove(winner);
                try
                {
                    IpDetails res = await winner.ConfigureAwait(false);
                    if (res != null && res.Reachable && !string.IsNullOrEmpty(res.CountryCode))
                    {
                        return res;
                    }
                }
                catch { }
            }

            return await FetchIpv4Async().ConfigureAwait(false);
        }

        public static async Task<ScanReport> RunFullScanAsync(bool requireUsaIp, Action<string> onProgress, CancellationToken ct)
        {
            ScanReport report = new ScanReport();

            if (onProgress != null) onProgress("Verificando IPv4, IPv6 y STUN UDP...");

            InspectLocalAdapters(report.Stun);

            Task<IpDetails> tIpv4 = FetchIpv4Async();
            Task<IpDetails> tIpv6 = FetchIpv6Async();
            Task<string> tStun = QueryStunPublicIpv4Async();
            Task<List<DnsServerEntry>> tDns = RunDnsLeakDetectionAsync(report, onProgress, ct);

            await Task.WhenAll(tIpv4, tIpv6, tStun);

            report.Ipv4 = tIpv4.Result;
            report.Ipv6 = tIpv6.Result;

            report.Stun.Checked = true;
            report.Stun.PublicUdpIp = tStun.Result ?? "";
            if (!string.IsNullOrEmpty(report.Stun.PublicUdpIp) && report.Ipv4.Reachable)
            {
                report.Stun.MatchesIpv4 = string.Equals(
                    report.Stun.PublicUdpIp.Trim(),
                    report.Ipv4.Ip.Trim(),
                    StringComparison.OrdinalIgnoreCase);

                if (!report.Stun.MatchesIpv4)
                {
                    IpDetails stunGeo = await FetchIpLeakJsonAsync("https://ipleak.net/json/" + report.Stun.PublicUdpIp.Trim(), 3500);
                    if (stunGeo.Reachable)
                    {
                        report.Stun.PublicUdpCountryCode = stunGeo.CountryCode;
                        report.Stun.PublicUdpCountryName = stunGeo.CountryName;
                    }
                }
                else
                {
                    report.Stun.PublicUdpCountryCode = report.Ipv4.CountryCode;
                    report.Stun.PublicUdpCountryName = report.Ipv4.CountryName;
                }
            }
            else
            {
                report.Stun.MatchesIpv4 = true;
            }

            report.DnsServers = await tDns;
            report.Timestamp = DateTime.Now;

            EvaluateLeakVerdict(report, requireUsaIp);
            return report;
        }

        private static void InspectLocalAdapters(StunResult stun)
        {
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                foreach (NetworkInterface nic in nics)
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    string desc = (nic.Name + " " + nic.Description).ToLowerInvariant();
                    if (IsIgnoredVirtualAdapter(desc)) continue;

                    bool looksLikeVpn = desc.Contains("protun") || desc.Contains("proton") ||
                                        desc.Contains("wireguard") || desc.Contains("wintun") ||
                                        desc.Contains("openvpn") || desc.Contains("nordlynx") ||
                                        desc.Contains("mullvad") || desc.Contains("surfshark") ||
                                        desc.Contains("eddie") || desc.Contains("tailscale") ||
                                        desc.Contains("tap-windows") || desc.Contains("vpn") ||
                                        nic.NetworkInterfaceType == NetworkInterfaceType.Ppp;

                    if (looksLikeVpn && string.IsNullOrEmpty(stun.VpnAdapterName))
                    {
                        stun.VpnAdapterName = nic.Name;
                    }

                    IPInterfaceProperties props = nic.GetIPProperties();
                    foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                    {
                        if (uni.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            string ip = uni.Address.ToString();
                            if (!ip.StartsWith("127.") && !ip.StartsWith("169.254."))
                            {
                                string tag = looksLikeVpn ? (ip + " [TUN]") : ip;
                                if (!stun.LocalIps.Contains(tag))
                                    stun.LocalIps.Add(tag);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private static async Task<IpDetails> FetchIpv4Async()
        {
            IpDetails d = await FetchIpLeakJsonAsync("https://ipv4.ipleak.net/json/", 5000);
            if (d.Reachable) return d;

            // Encrypted HTTPS fallback (never plaintext HTTP)
            try
            {
                string raw = await HttpGetAsync("https://ipwho.is/", 4000);
                if (!string.IsNullOrEmpty(raw))
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> map = ser.Deserialize<Dictionary<string, object>>(raw);
                    if (map != null && map.ContainsKey("success") && Convert.ToBoolean(map["success"]))
                    {
                        d.Ip = GetStr(map, "ip");
                        d.CountryName = GetStr(map, "country");
                        d.CountryCode = GetStr(map, "country_code").ToUpperInvariant();
                        d.RegionName = GetStr(map, "region");
                        d.CityName = GetStr(map, "city");
                        if (map.ContainsKey("connection") && map["connection"] is Dictionary<string, object>)
                        {
                            Dictionary<string, object> conn = (Dictionary<string, object>)map["connection"];
                            d.IspName = GetStr(conn, "isp");
                            string asn = GetStr(conn, "asn");
                            if (!string.IsNullOrEmpty(asn)) d.Asn = "AS" + asn;
                        }
                        d.Reachable = !string.IsNullOrEmpty(d.Ip);
                    }
                }
            }
            catch (Exception ex)
            {
                d.Error = ex.Message;
            }

            // Direct IP-literal HTTPS fallback (zero DNS resolution required, immune to transient DNS cache delays)
            IpDetails cf = await FetchCloudflareTraceByIpAsync(3000);
            if (cf.Reachable) return cf;

            return d;
        }

        private static async Task<IpDetails> FetchCloudflareTraceByIpAsync(int timeoutMs)
        {
            IpDetails d1 = await FetchSingleCloudflareTraceAsync("https://1.1.1.1/cdn-cgi/trace", timeoutMs).ConfigureAwait(false);
            if (d1.Reachable) return d1;
            return await FetchSingleCloudflareTraceAsync("https://1.0.0.1/cdn-cgi/trace", timeoutMs).ConfigureAwait(false);
        }

        private static async Task<IpDetails> FetchSingleCloudflareTraceAsync(string url, int timeoutMs)
        {
            try
            {
                string raw = await HttpGetAsync(url, timeoutMs).ConfigureAwait(false);
                if (string.IsNullOrEmpty(raw)) return new IpDetails();

                string ip = "";
                string loc = "";
                string colo = "";
                string[] lines = raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string line in lines)
                {
                    if (line.StartsWith("ip=", StringComparison.OrdinalIgnoreCase))
                        ip = line.Substring(3).Trim();
                    else if (line.StartsWith("loc=", StringComparison.OrdinalIgnoreCase))
                        loc = line.Substring(4).Trim().ToUpperInvariant();
                    else if (line.StartsWith("colo=", StringComparison.OrdinalIgnoreCase))
                        colo = line.Substring(5).Trim().ToUpperInvariant();
                }

                // Only accept IPv4 here so IPv4 card remains accurate
                if (!string.IsNullOrEmpty(ip) && ip.Contains(".") && !string.IsNullOrEmpty(loc))
                {
                    return new IpDetails
                    {
                        Ip = ip,
                        CountryCode = loc,
                        CountryName = loc == "US" ? "United States" : loc,
                        IspName = !string.IsNullOrEmpty(colo) ? ("Anycast Edge " + colo) : "Direct TLS",
                        Reachable = true
                    };
                }
            }
            catch { }
            return new IpDetails();
        }

        private static async Task<IpDetails> FetchIpv6Async()
        {
            return await FetchIpLeakJsonAsync("https://ipv6.ipleak.net/json/", 3200);
        }

        private static async Task<IpDetails> FetchIpLeakJsonAsync(string url, int timeoutMs)
        {
            IpDetails details = new IpDetails();
            try
            {
                string raw = await HttpGetAsync(url, timeoutMs);
                if (string.IsNullOrEmpty(raw)) return details;

                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> map = ser.Deserialize<Dictionary<string, object>>(raw);
                if (map != null)
                {
                    details.Ip = GetStr(map, "ip");
                    details.CountryCode = GetStr(map, "country_code").ToUpperInvariant();
                    details.CountryName = GetStr(map, "country_name");
                    details.RegionName = GetStr(map, "region_name");
                    details.CityName = GetStr(map, "city_name");
                    details.IspName = GetStr(map, "isp_name");
                    string asn = GetStr(map, "as_number");
                    if (!string.IsNullOrEmpty(asn)) details.Asn = "AS" + asn;
                    string tor = GetStr(map, "tor");
                    details.IsTor = string.Equals(tor, "true", StringComparison.OrdinalIgnoreCase) || tor == "1";
                    details.Reachable = !string.IsNullOrEmpty(details.Ip);
                }
            }
            catch (Exception ex)
            {
                details.Error = ex.Message;
            }
            return details;
        }

        private static Task<string> QueryStunPublicIpv4Async()
        {
            return Task.Run(() =>
            {
                string[][] servers = new string[][]
                {
                    new string[] { "stun.cloudflare.com", "3478" },
                    new string[] { "stun.l.google.com", "19302" },
                    new string[] { "stun1.l.google.com", "19302" }
                };

                foreach (string[] srv in servers)
                {
                    try
                    {
                        IPAddress[] addrs = Dns.GetHostAddresses(srv[0]);
                        IPAddress targetV4 = null;
                        foreach (IPAddress a in addrs)
                        {
                            if (a.AddressFamily == AddressFamily.InterNetwork)
                            {
                                targetV4 = a;
                                break;
                            }
                        }
                        if (targetV4 == null) continue;

                        using (UdpClient udp = new UdpClient(AddressFamily.InterNetwork))
                        {
                            udp.Client.ReceiveTimeout = 2000;
                            udp.Client.SendTimeout = 2000;

                            byte[] req = new byte[20];
                            req[0] = 0x00; req[1] = 0x01;
                            req[2] = 0x00; req[3] = 0x00;
                            req[4] = 0x21; req[5] = 0x12; req[6] = 0xA4; req[7] = 0x42;
                            byte[] txId = new byte[12];
                            lock (RngLock) { Rng.NextBytes(txId); }
                            Buffer.BlockCopy(txId, 0, req, 8, 12);

                            IPEndPoint ep = new IPEndPoint(targetV4, int.Parse(srv[1]));
                            udp.Send(req, req.Length, ep);

                            IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                            byte[] resp = udp.Receive(ref remote);
                            string parsedIp = ParseStunResponse(resp);
                            if (!string.IsNullOrEmpty(parsedIp))
                                return parsedIp;
                        }
                    }
                    catch { }
                }
                return "";
            });
        }

        private static string ParseStunResponse(byte[] buf)
        {
            if (buf == null || buf.Length < 20) return "";
            if (buf[0] != 0x01 || buf[1] != 0x01) return "";

            int msgLen = (buf[2] << 8) | buf[3];
            int idx = 20;
            int limit = Math.Min(buf.Length, 20 + msgLen);

            string fallbackMapped = "";

            while (idx + 4 <= limit)
            {
                int attrType = (buf[idx] << 8) | buf[idx + 1];
                int attrLen = (buf[idx + 2] << 8) | buf[idx + 3];
                idx += 4;
                if (idx + attrLen > limit) break;

                if ((attrType == 0x0020 || attrType == 0x0001) && attrLen >= 8)
                {
                    byte family = buf[idx + 1];
                    if (family == 0x01)
                    {
                        byte b0 = buf[idx + 4];
                        byte b1 = buf[idx + 5];
                        byte b2 = buf[idx + 6];
                        byte b3 = buf[idx + 7];
                        if (attrType == 0x0020)
                        {
                            b0 ^= 0x21;
                            b1 ^= 0x12;
                            b2 ^= 0xA4;
                            b3 ^= 0x42;
                            return string.Format("{0}.{1}.{2}.{3}", b0, b1, b2, b3);
                        }
                        else
                        {
                            fallbackMapped = string.Format("{0}.{1}.{2}.{3}", b0, b1, b2, b3);
                        }
                    }
                }

                int pad = (4 - (attrLen % 4)) % 4;
                idx += attrLen + pad;
            }
            return fallbackMapped;
        }

        private static async Task<List<DnsServerEntry>> RunDnsLeakDetectionAsync(
            ScanReport report,
            Action<string> onProgress,
            CancellationToken ct)
        {
            ConcurrentDictionary<string, DnsServerEntry> found = new ConcurrentDictionary<string, DnsServerEntry>();
            int probes = 0;

            if (onProgress != null) onProgress("Enviando sondas aleatorias de fuga DNS...");

            List<Task> ednsTasks = new List<Task>();
            for (int i = 0; i < 6; i++)
            {
                ednsTasks.Add(Task.Run(async () =>
                {
                    if (ct.IsCancellationRequested) return;
                    string sub = RandomAlphaNum(32);
                    Interlocked.Increment(ref probes);
                    string raw = await HttpGetAsync("http://" + sub + ".edns.ip-api.com/json", 3800);
                    if (string.IsNullOrEmpty(raw)) return;
                    try
                    {
                        JavaScriptSerializer ser = new JavaScriptSerializer();
                        Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(raw);
                        if (root != null && root.ContainsKey("dns"))
                        {
                            Dictionary<string, object> dnsObj = root["dns"] as Dictionary<string, object>;
                            if (dnsObj != null)
                            {
                                string dnsIp = GetStr(dnsObj, "ip");
                                string geo = GetStr(dnsObj, "geo");
                                if (!string.IsNullOrEmpty(dnsIp))
                                {
                                    string country = "";
                                    string isp = geo;
                                    int dash = geo.IndexOf(" - ");
                                    if (dash > 0)
                                    {
                                        country = geo.Substring(0, dash).Trim();
                                        isp = geo.Substring(dash + 3).Trim();
                                    }

                                    found.AddOrUpdate(
                                        dnsIp,
                                        new DnsServerEntry
                                        {
                                            Ip = dnsIp,
                                            CountryName = country,
                                            IspName = isp,
                                            Hits = 1
                                        },
                                        (k, existing) =>
                                        {
                                            Interlocked.Increment(ref existing.Hits);
                                            return existing;
                                        });
                                }
                            }
                        }
                    }
                    catch { }
                }));
            }

            Task bashWsTask = Task.Run(async () =>
            {
                try
                {
                    string leakId = await HttpGetAsync("https://bash.ws/id", 3000);
                    if (string.IsNullOrEmpty(leakId)) return;
                    leakId = leakId.Trim();
                    if (leakId.Length == 0 || leakId.Length > 24) return;

                    List<Task> dnsLookups = new List<Task>();
                    for (int i = 1; i <= 10; i++)
                    {
                        int idx = i;
                        dnsLookups.Add(Task.Run(() =>
                        {
                            Interlocked.Increment(ref probes);
                            try { Dns.GetHostAddresses(idx + "." + leakId + ".bash.ws"); } catch { }
                        }));
                    }
                    await Task.WhenAny(Task.WhenAll(dnsLookups), Task.Delay(1800));

                    string resRaw = await HttpGetAsync("https://bash.ws/dnsleak/test/" + leakId + "?json", 3200);
                    if (string.IsNullOrEmpty(resRaw)) return;

                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    object[] items = ser.Deserialize<object[]>(resRaw);
                    if (items == null) return;

                    foreach (object item in items)
                    {
                        Dictionary<string, object> entry = item as Dictionary<string, object>;
                        if (entry == null) continue;
                        if (GetStr(entry, "type") != "dns") continue;

                        string ip = GetStr(entry, "ip");
                        if (string.IsNullOrEmpty(ip)) continue;

                        string cc = GetStr(entry, "country");
                        string cn = GetStr(entry, "country_name");
                        string asn = GetStr(entry, "asn");
                        string isp = "";
                        if (!string.IsNullOrEmpty(asn))
                        {
                            int sp = asn.IndexOf(' ');
                            if (sp > 0)
                            {
                                isp = asn.Substring(sp + 1).Trim();
                                asn = asn.Substring(0, sp).Trim();
                            }
                        }

                        found.AddOrUpdate(
                            ip,
                            new DnsServerEntry
                            {
                                Ip = ip,
                                CountryCode = cc != null ? cc.ToUpperInvariant() : "",
                                CountryName = cn,
                                IspName = isp,
                                Asn = asn,
                                Hits = 1
                            },
                            (k, existing) =>
                            {
                                Interlocked.Increment(ref existing.Hits);
                                if (string.IsNullOrEmpty(existing.CountryCode) && !string.IsNullOrEmpty(cc))
                                    existing.CountryCode = cc.ToUpperInvariant();
                                if (string.IsNullOrEmpty(existing.Asn) && !string.IsNullOrEmpty(asn))
                                    existing.Asn = asn;
                                if (string.IsNullOrEmpty(existing.IspName) && !string.IsNullOrEmpty(isp))
                                    existing.IspName = isp;
                                return existing;
                            });
                    }
                }
                catch { }
            });

            await Task.WhenAll(
                Task.WhenAll(ednsTasks),
                bashWsTask,
                RunIpLeakNativeDnsSessionAsync(found, () => Interlocked.Increment(ref probes), ct));

            report.DnsProbesSent = probes;

            if (onProgress != null && found.Count > 0)
                onProgress("Consultando detalles de DNS en IPLeak.net...");

            List<DnsServerEntry> list = new List<DnsServerEntry>(found.Values);
            List<Task> enrichTasks = new List<Task>();
            int enrichCount = 0;
            foreach (DnsServerEntry entry in list)
            {
                if (enrichCount >= 12) break;
                if (string.IsNullOrEmpty(entry.Asn) || string.IsNullOrEmpty(entry.CountryCode))
                {
                    enrichCount++;
                    DnsServerEntry target = entry;
                    enrichTasks.Add(Task.Run(async () =>
                    {
                        IpDetails info = await FetchIpLeakJsonAsync("https://ipleak.net/json/" + target.Ip, 3500);
                        if (info.Reachable)
                        {
                            if (!string.IsNullOrEmpty(info.CountryCode)) target.CountryCode = info.CountryCode;
                            if (!string.IsNullOrEmpty(info.CountryName)) target.CountryName = info.CountryName;
                            if (!string.IsNullOrEmpty(info.IspName)) target.IspName = info.IspName;
                            if (!string.IsNullOrEmpty(info.Asn)) target.Asn = info.Asn;
                        }
                    }));
                }
            }
            if (enrichTasks.Count > 0)
                await Task.WhenAll(enrichTasks);

            list.Sort((a, b) => b.Hits.CompareTo(a.Hits));
            return list;
        }

        private static async Task RunIpLeakNativeDnsSessionAsync(
            ConcurrentDictionary<string, DnsServerEntry> found,
            Action onProbe,
            CancellationToken ct)
        {
            try
            {
                string session = RandomAlphaNum(40);
                List<Task> tasks = new List<Task>();
                for (int i = 1; i <= 4; i++)
                {
                    int idx = i;
                    tasks.Add(Task.Run(async () =>
                    {
                        if (ct.IsCancellationRequested) return;
                        onProbe();
                        string label = RandomAlphaNum(8) + idx;
                        string raw = await HttpGetAsync("https://" + session + "-" + label + ".ipleak.net/dnsdetection/", 3500);
                        ParseIpLeakDnsDetectionJson(raw, found);
                    }));
                }
                await Task.WhenAll(tasks);

                if (!ct.IsCancellationRequested)
                {
                    onProbe();
                    string finalRaw = await HttpGetAsync("https://" + session + "-collect.ipleak.net/dnsdetection/", 3500);
                    ParseIpLeakDnsDetectionJson(finalRaw, found);
                }
            }
            catch { }
        }

        private static void ParseIpLeakDnsDetectionJson(string raw, ConcurrentDictionary<string, DnsServerEntry> found)
        {
            if (string.IsNullOrEmpty(raw)) return;
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(raw);
                if (root == null || !root.ContainsKey("ip") || root["ip"] == null) return;

                Dictionary<string, object> ipMap = root["ip"] as Dictionary<string, object>;
                if (ipMap != null)
                {
                    foreach (string dnsIp in ipMap.Keys)
                    {
                        if (string.IsNullOrEmpty(dnsIp)) continue;
                        found.AddOrUpdate(
                            dnsIp,
                            new DnsServerEntry { Ip = dnsIp, Hits = 1 },
                            (k, ex) => { Interlocked.Increment(ref ex.Hits); return ex; });
                    }
                    return;
                }

                object[] ipArr = root["ip"] as object[];
                if (ipArr != null)
                {
                    foreach (object item in ipArr)
                    {
                        string dnsIp = Convert.ToString(item).Trim();
                        if (string.IsNullOrEmpty(dnsIp)) continue;
                        found.AddOrUpdate(
                            dnsIp,
                            new DnsServerEntry { Ip = dnsIp, Hits = 1 },
                            (k, ex) => { Interlocked.Increment(ref ex.Hits); return ex; });
                    }
                }
            }
            catch { }
        }

        private static void EvaluateLeakVerdict(ScanReport r, bool requireUsaIp)
        {
            if (!r.Ipv4.Reachable && !r.Ipv6.Reachable)
            {
                r.Level = LeakLevel.Offline;
                r.StatusTitle = "SIN CONEXIÓN";
                r.StatusSubtitle = "No se pudo contactar con los servidores de verificación.";
                return;
            }

            // STRICT USA GUARD CHECK
            if (requireUsaIp)
            {
                if (r.Ipv4.Reachable && !string.Equals(r.Ipv4.CountryCode, "US", StringComparison.OrdinalIgnoreCase))
                {
                    r.IsUsaCompliant = false;
                    r.DetectedForeignIp = r.Ipv4.Ip;
                    r.DetectedForeignCountry = FormatCountry(r.Ipv4.CountryName, r.Ipv4.CountryCode);
                    r.DetectedForeignProvider = r.Ipv4.ProviderSummary;
                    r.NonUsaReason = "Tu IP pública IPv4 no pertenece a Estados Unidos.";
                    r.Level = LeakLevel.Leak;
                    r.StatusTitle = "¡ALERTA: IP FUERA DE USA!";
                    r.StatusSubtitle = "Detectado: " + r.DetectedForeignCountry + " · " + r.Ipv4.IspName;
                    return;
                }

                if (r.Ipv6.Reachable && !string.Equals(r.Ipv6.CountryCode, "US", StringComparison.OrdinalIgnoreCase))
                {
                    r.IsUsaCompliant = false;
                    r.DetectedForeignIp = r.Ipv6.Ip;
                    r.DetectedForeignCountry = FormatCountry(r.Ipv6.CountryName, r.Ipv6.CountryCode);
                    r.DetectedForeignProvider = r.Ipv6.ProviderSummary;
                    r.NonUsaReason = "Fuga de conexión IPv6 fuera de Estados Unidos.";
                    r.Level = LeakLevel.Leak;
                    r.StatusTitle = "¡ALERTA: IPv6 FUERA DE USA!";
                    r.StatusSubtitle = "IPv6 en " + r.DetectedForeignCountry + " · " + r.Ipv6.IspName;
                    return;
                }

                if (!r.Stun.MatchesIpv4 &&
                    !string.IsNullOrEmpty(r.Stun.PublicUdpCountryCode) &&
                    !string.Equals(r.Stun.PublicUdpCountryCode, "US", StringComparison.OrdinalIgnoreCase))
                {
                    r.IsUsaCompliant = false;
                    r.DetectedForeignIp = r.Stun.PublicUdpIp;
                    r.DetectedForeignCountry = FormatCountry(r.Stun.PublicUdpCountryName, r.Stun.PublicUdpCountryCode);
                    r.DetectedForeignProvider = "Tráfico UDP / WebRTC STUN";
                    r.NonUsaReason = "Fuga UDP/WebRTC detectada fuera de Estados Unidos.";
                    r.Level = LeakLevel.Leak;
                    r.StatusTitle = "¡ALERTA: UDP FUERA DE USA!";
                    r.StatusSubtitle = "STUN UDP sale por " + r.DetectedForeignCountry + " (" + r.Stun.PublicUdpIp + ")";
                    return;
                }
            }

            List<string> issues = new List<string>();
            List<string> warnings = new List<string>();

            if (!string.IsNullOrEmpty(r.Stun.PublicUdpIp) && r.Ipv4.Reachable && !r.Stun.MatchesIpv4)
            {
                issues.Add("Fuga UDP/WebRTC detectada (IP STUN distinta a IPv4)");
            }

            if (r.Ipv4.Reachable && r.Ipv6.Reachable)
            {
                bool sameCountry = string.Equals(r.Ipv4.CountryCode, r.Ipv6.CountryCode, StringComparison.OrdinalIgnoreCase);
                bool sameAsn = !string.IsNullOrEmpty(r.Ipv4.Asn) && string.Equals(r.Ipv4.Asn, r.Ipv6.Asn, StringComparison.OrdinalIgnoreCase);
                if (!sameAsn && !sameCountry)
                    issues.Add("Posible fuga IPv6 (proveedor/país distinto a IPv4)");
                else if (!sameAsn)
                    warnings.Add("IPv6 activa en red distinta (" + r.Ipv6.IspName + ")");
            }

            HashSet<string> externalDnsProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool anyDifferentCountryDns = false;
            string ipv4NormIsp = NormalizeProviderName(r.Ipv4.IspName);

            foreach (DnsServerEntry dns in r.DnsServers)
            {
                string dnsNormIsp = NormalizeProviderName(dns.IspName);

                bool sameAsn = !string.IsNullOrEmpty(r.Ipv4.Asn) &&
                               !string.IsNullOrEmpty(dns.Asn) &&
                               string.Equals(r.Ipv4.Asn, dns.Asn, StringComparison.OrdinalIgnoreCase);

                bool sameIsp = !string.IsNullOrEmpty(ipv4NormIsp) &&
                               !string.IsNullOrEmpty(dnsNormIsp) &&
                               (string.Equals(ipv4NormIsp, dnsNormIsp, StringComparison.OrdinalIgnoreCase) ||
                                ipv4NormIsp.Contains(dnsNormIsp) ||
                                dnsNormIsp.Contains(ipv4NormIsp));

                bool wellKnownPublicDns = IsWellKnownPublicDns(dns.IspName, dns.Asn);

                if (!sameAsn && !sameIsp)
                {
                    string provKey = !string.IsNullOrEmpty(dnsNormIsp) ? dnsNormIsp : dns.Asn;
                    if (!string.IsNullOrEmpty(provKey))
                        externalDnsProviders.Add(provKey);

                    if (!string.IsNullOrEmpty(r.Ipv4.CountryCode) &&
                        !string.IsNullOrEmpty(dns.CountryCode) &&
                        !string.Equals(r.Ipv4.CountryCode, dns.CountryCode, StringComparison.OrdinalIgnoreCase))
                    {
                        dns.IsSuspicious = !wellKnownPublicDns;
                        if (!wellKnownPublicDns)
                        {
                            anyDifferentCountryDns = true;
                        }
                    }
                }
            }

            if (anyDifferentCountryDns)
            {
                warnings.Add("DNS detectado en otro país/proveedor — revisa la lista DNS");
            }
            else if (externalDnsProviders.Count > 1)
            {
                warnings.Add("Múltiples proveedores DNS externos respondiendo (" + externalDnsProviders.Count + ")");
            }

            if (issues.Count > 0)
            {
                r.Level = LeakLevel.Leak;
                r.StatusTitle = "FUGA DETECTADA";
                r.StatusSubtitle = issues[0];
            }
            else if (warnings.Count > 0)
            {
                r.Level = LeakLevel.Warning;
                r.StatusTitle = "REVISAR DNS / RED";
                r.StatusSubtitle = warnings[0];
            }
            else
            {
                r.Level = LeakLevel.Safe;
                r.StatusTitle = requireUsaIp ? "PROTEGIDO EN USA (SIN FUGAS)" : "SIN FUGAS DETECTADAS";
                string vpnBadge = !string.IsNullOrEmpty(r.Stun.VpnAdapterName)
                    ? ("Túnel " + r.Stun.VpnAdapterName + " · ")
                    : "";
                r.StatusSubtitle = vpnBadge + "IP EE.UU., STUN UDP y DNS seguros (" + r.DnsServers.Count + " DNS)";
            }
        }

        private static string FormatCountry(string name, string code)
        {
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(code))
                return name + " [" + code + "]";
            if (!string.IsNullOrEmpty(name))
                return name;
            if (!string.IsNullOrEmpty(code))
                return "[" + code + "]";
            return "País desconocido";
        }

        private static string NormalizeProviderName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string s = name.Trim().ToLowerInvariant();
            string[] suffixes = new string[] { " limited", " ltd.", " ltd", " llc", " inc.", " inc", " corp.", " corp", " gmbh", " s.a.", " sa" };
            foreach (string suf in suffixes)
            {
                if (s.EndsWith(suf))
                    s = s.Substring(0, s.Length - suf.Length).Trim();
            }
            return s;
        }

        private static bool IsWellKnownPublicDns(string isp, string asn)
        {
            string s = ((isp ?? "") + " " + (asn ?? "")).ToLowerInvariant();
            return s.Contains("cloudflare") || s.Contains("as13335") ||
                   s.Contains("google") || s.Contains("as15169") ||
                   s.Contains("quad9") || s.Contains("pch") ||
                   s.Contains("nextdns") || s.Contains("opendns") ||
                   s.Contains("adguard") || s.Contains("controld");
        }

        private static async Task<string> HttpGetAsync(string url, int timeoutMs)
        {
            try
            {
                using (CancellationTokenSource cts = new CancellationTokenSource(timeoutMs))
                using (HttpResponseMessage resp = await SharedHttp.GetAsync(url, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return "";
                    return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            catch
            {
                return "";
            }
        }

        private static string RandomAlphaNum(int length)
        {
            const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
            char[] buf = new char[length];
            lock (RngLock)
            {
                for (int i = 0; i < length; i++)
                    buf[i] = chars[Rng.Next(chars.Length)];
            }
            return new string(buf);
        }

        private static string GetStr(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return "";
            return Convert.ToString(dict[key]).Trim();
        }
    }
}
