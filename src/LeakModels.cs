using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace IPLeakWidget
{
    public enum LeakLevel
    {
        Checking,
        Safe,
        Warning,
        Leak,
        Offline,
        LocalIpMode
    }

    public enum ProtectionMode
    {
        FullVpnKillSwitch = 0, // Requires USA VPN; blocks ALL processes + siren if VPN drops or IP != US
        LocalIpBlockAntigravity = 1 // Allows normal browsing with real local IP; strictly blocks Antigravity IDE (Firewall + Process launch)
    }

    public class IpDetails
    {
        public string Ip = "";
        public string CountryCode = "";
        public string CountryName = "";
        public string RegionName = "";
        public string CityName = "";
        public string IspName = "";
        public string Asn = "";
        public bool IsTor = false;
        public bool Reachable = false;
        public string Error = "";

        public string LocationSummary
        {
            get
            {
                List<string> parts = new List<string>();
                if (!string.IsNullOrEmpty(CityName)) parts.Add(CityName);
                if (!string.IsNullOrEmpty(RegionName) && RegionName != CityName) parts.Add(RegionName);
                if (!string.IsNullOrEmpty(CountryName)) parts.Add(CountryName);
                return parts.Count > 0 ? string.Join(", ", parts.ToArray()) : "Ubicación desconocida";
            }
        }

        public string ProviderSummary
        {
            get
            {
                if (!string.IsNullOrEmpty(IspName) && !string.IsNullOrEmpty(Asn))
                    return IspName + " (" + Asn + ")";
                if (!string.IsNullOrEmpty(IspName))
                    return IspName;
                if (!string.IsNullOrEmpty(Asn))
                    return Asn;
                return "Proveedor desconocido";
            }
        }
    }

    public class StunResult
    {
        public bool Checked = false;
        public string PublicUdpIp = "";
        public string PublicUdpCountryCode = "";
        public string PublicUdpCountryName = "";
        public List<string> LocalIps = new List<string>();
        public string VpnAdapterName = "";
        public bool MatchesIpv4 = true;
    }

    public class DnsServerEntry
    {
        public string Ip = "";
        public string CountryCode = "";
        public string CountryName = "";
        public string IspName = "";
        public string Asn = "";
        public int Hits = 1;
        public bool IsSuspicious = false;
    }

    public class ScanReport
    {
        public DateTime Timestamp = DateTime.Now;
        public LeakLevel Level = LeakLevel.Checking;
        public string StatusTitle = "Analizando red...";
        public string StatusSubtitle = "Consultando IPv4, IPv6, STUN y servidores DNS";
        public IpDetails Ipv4 = new IpDetails();
        public IpDetails Ipv6 = new IpDetails();
        public StunResult Stun = new StunResult();
        public List<DnsServerEntry> DnsServers = new List<DnsServerEntry>();
        public int DnsProbesSent = 0;

        // USA Guard Enforcement
        public bool IsUsaCompliant = true;
        public string NonUsaReason = "";
        public string DetectedForeignCountry = "";
        public string DetectedForeignIp = "";
        public string DetectedForeignProvider = "";
    }

    public class ProtectedAppEntry
    {
        public string Name = "";
        public string ProcessName = "";
        public string ExecutablePath = "";
        public string FolderPath = "";
        public bool Enabled = true;
        public bool TerminateOnBlock = true;
    }

    public class WidgetConfig
    {
        public int X = -99999;
        public int Y = -99999;
        public bool CompactMode = false;
        public bool TopMost = false;
        public bool AlwaysOnDesktop = true;
        public bool AutoStartWithWindows = true;
        public bool PrivacyMask = false;
        public double Opacity = 0.96;

        // USA IP Guard & Emergency Kill Switch settings
        public ProtectionMode Mode = ProtectionMode.FullVpnKillSwitch;
        public bool AutoRearmVpnModeOnTunnelConnect = true;
        public bool RequireUsaIp = true;
        public bool KillSwitchEnabled = true;
        public bool LockOnAnyIpChange = true;
        public bool AutoUnlockWhenSafeUsa = true;
        public bool RequireVpnTunnelAdapter = true;
        public bool AlertSoundEnabled = true;
        public bool AlertPopupEnabled = false; // Non-invasive by default: no surprise popups stealing focus
        public int HeartbeatSeconds = 15; // Fast 15s lightweight heartbeat + 1s local tunnel watchdog
        public bool HasInitializedProtectedApps = false;
        public List<ProtectedAppEntry> ProtectedApps = new List<ProtectedAppEntry>();

        private static string ConfigPath
        {
            get
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string dir = !string.IsNullOrEmpty(localApp)
                    ? Path.Combine(localApp, "IPLeakDesktopGuard")
                    : AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(dir, "widget_config.json");
            }
        }

        private static string LegacyConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "widget_config.json"); }
        }

        public static WidgetConfig Load()
        {
            try
            {
                string path = File.Exists(ConfigPath) ? ConfigPath : (File.Exists(LegacyConfigPath) ? LegacyConfigPath : "");
                if (!string.IsNullOrEmpty(path))
                {
                    string json = File.ReadAllText(path);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    WidgetConfig cfg = ser.Deserialize<WidgetConfig>(json);
                    if (cfg != null)
                    {
                        if (cfg.Opacity < 0.55 || cfg.Opacity > 1.0) cfg.Opacity = 0.96;
                        if (cfg.HeartbeatSeconds < 10) cfg.HeartbeatSeconds = 15;
                        if (cfg.ProtectedApps == null) cfg.ProtectedApps = new List<ProtectedAppEntry>();
                        cfg.EnsureDefaultProtectedAppsIfNeeded();
                        return cfg;
                    }
                }
            }
            catch { }
            WidgetConfig fresh = new WidgetConfig();
            fresh.EnsureDefaultProtectedAppsIfNeeded();
            return fresh;
        }

        public void EnsureDefaultProtectedAppsIfNeeded()
        {
            if (HasInitializedProtectedApps) return;
            HasInitializedProtectedApps = true;

            if (ProtectedApps == null)
                ProtectedApps = new List<ProtectedAppEntry>();

            if (ProtectedApps.Count == 0)
            {
                // Auto-detect Antigravity IDE if installed on this machine so existing setups stay protected seamlessly.
                // On machines without Antigravity, the user can pick any app from the Protected Apps selector.
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string[] candidates = new string[]
                {
                    Path.Combine(localApp, @"Programs\antigravity"),
                    Path.Combine(localApp, @"Programs\Antigravity"),
                    Path.Combine(progFiles, "Antigravity")
                };

                foreach (string dir in candidates)
                {
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    {
                        string mainExe = Path.Combine(dir, "Antigravity.exe");
                        ProtectedApps.Add(new ProtectedAppEntry
                        {
                            Name = "Antigravity IDE",
                            ProcessName = "Antigravity",
                            ExecutablePath = File.Exists(mainExe) ? mainExe : "",
                            FolderPath = dir,
                            Enabled = true,
                            TerminateOnBlock = true
                        });
                        break;
                    }
                }
                Save();
            }
        }

        public void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(ConfigPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string json = ser.Serialize(this);
                File.WriteAllText(ConfigPath, json);
            }
            catch { }
        }
    }
}
