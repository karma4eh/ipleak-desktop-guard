using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace IPLeakWidget
{
    /// <summary>
    /// Dual-Mode Firewall & Process Guard:
    /// 1) Global Emergency Kill Switch: Blocks outbound traffic for ALL non-VPN processes when VPN drops or IP leaves USA.
    /// 2) Antigravity-Only Guard ("Modo Mi IP Local"): Allows all normal internet/apps on the user's real IP,
    ///    while strictly blocking Antigravity IDE in Windows Firewall (0-byte guarantee) AND preventing Antigravity from opening.
    /// </summary>
    public static class KillSwitchManager
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint processAccess, bool bInheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const string GlobalRulePrefix = "IPLeakGuard_Block_";
        private const string GlobalRuleGroup = "IPLeakGuard_KillSwitch";

        private const string AgyRulePrefix = "IPLeakGuard_AgyOnly_";
        private const string AgyRuleGroup = "IPLeakGuard_AntigravityGuard";

        private const int NET_FW_RULE_DIR_OUT = 2;
        private const int NET_FW_ACTION_BLOCK = 0;
        private const int NET_FW_IP_PROTOCOL_ANY = 256;
        private const int NET_FW_PROFILE2_ALL = 0x7FFFFFFF;

        private static readonly object LockObj = new object();
        private static bool _isLocked = false;
        private static bool _isAntigravityOnlyLocked = false;
        private static string _lockReason = "";
        private static DateTime _lockedSince = DateTime.MinValue;
        private static readonly HashSet<string> _blockedExePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _agyBlockedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> _sampleBlockedNames = new List<string>();
        private static string _lastError = "";

        public static bool IsLocked
        {
            get { return _isLocked; }
        }

        public static bool IsAntigravityLocked
        {
            get { return _isAntigravityOnlyLocked || _isLocked; }
        }

        public static bool IsAntigravityFirewallRuleActive
        {
            get { return _isAntigravityOnlyLocked; }
        }

        public static string LockReason
        {
            get { return _lockReason; }
        }

        public static DateTime LockedSince
        {
            get { return _lockedSince; }
        }

        public static int BlockedAppsCount
        {
            get { lock (LockObj) { return _blockedExePaths.Count; } }
        }

        public static int BlockedAntigravityBinsCount
        {
            get { lock (LockObj) { return _agyBlockedPaths.Count; } }
        }

        public static string LastError
        {
            get { return _lastError; }
        }

        public static string BlockedAppsPreview
        {
            get
            {
                lock (LockObj)
                {
                    if (_sampleBlockedNames.Count == 0) return "Todos los navegadores y procesos activos";
                    return string.Join(", ", _sampleBlockedNames.ToArray());
                }
            }
        }

        public static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Checks if Antigravity IDE (Antigravity.exe or its language_server.exe) is currently running.
        /// </summary>
        public static bool IsAntigravityCurrentlyRunning()
        {
            try
            {
                Process[] p1 = Process.GetProcessesByName("Antigravity");
                if (p1 != null && p1.Length > 0)
                {
                    foreach (Process p in p1) { try { p.Dispose(); } catch { } }
                    return true;
                }

                Process[] p2 = Process.GetProcessesByName("language_server");
                if (p2 != null && p2.Length > 0)
                {
                    foreach (Process p in p2)
                    {
                        try
                        {
                            string path = GetProcessImagePathFast(p.Id);
                            if (!string.IsNullOrEmpty(path) && path.ToLowerInvariant().Contains("antigravity"))
                            {
                                p.Dispose();
                                return true;
                            }
                        }
                        catch { }
                        finally { try { p.Dispose(); } catch { } }
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Immediately closes any running Antigravity IDE processes (Antigravity.exe & Antigravity language_server.exe)
        /// so zero packets can leak on a non-USA IP, and returns true if at least one process was intercepted/closed.
        /// </summary>
        public static bool TerminateAntigravityProcesses()
        {
            bool killedAny = false;
            try
            {
                Process[] procs = Process.GetProcesses();
                foreach (Process p in procs)
                {
                    try
                    {
                        if (p.Id <= 4) continue;
                        string name = p.ProcessName;
                        bool matchName = string.Equals(name, "Antigravity", StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(name, "language_server", StringComparison.OrdinalIgnoreCase);
                        if (!matchName) continue;

                        string exePath = GetProcessImagePathFast(p.Id);
                        if (string.Equals(name, "Antigravity", StringComparison.OrdinalIgnoreCase) ||
                            (!string.IsNullOrEmpty(exePath) && exePath.ToLowerInvariant().Contains("antigravity")))
                        {
                            p.Kill();
                            killedAny = true;
                        }
                    }
                    catch { }
                    finally
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
            }
            catch { }
            return killedAny;
        }

        /// <summary>
        /// Collects all Antigravity IDE executables installed on the machine.
        /// </summary>
        public static HashSet<string> GetAntigravityExecutables()
        {
            HashSet<string> exes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

                string[] roots = new string[]
                {
                    Path.Combine(localApp, @"Programs\Antigravity"),
                    Path.Combine(progFiles, "Antigravity"),
                    Path.Combine(localApp, "Antigravity")
                };

                foreach (string root in roots)
                {
                    if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
                    {
                        string[] found = Directory.GetFiles(root, "*.exe", SearchOption.AllDirectories);
                        foreach (string f in found)
                        {
                            string fn = Path.GetFileName(f).ToLowerInvariant();
                            if (!fn.StartsWith("uninstall"))
                            {
                                exes.Add(f);
                            }
                        }
                    }
                }

                // Also inspect any running Antigravity process path just in case it's installed in a custom drive/folder
                Process[] running = Process.GetProcessesByName("Antigravity");
                foreach (Process p in running)
                {
                    try
                    {
                        string path = GetProcessImagePathFast(p.Id);
                        if (!string.IsNullOrEmpty(path) && File.Exists(path))
                        {
                            exes.Add(path);
                            string dir = Path.GetDirectoryName(path);
                            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                            {
                                foreach (string f in Directory.GetFiles(dir, "*.exe", SearchOption.AllDirectories))
                                {
                                    if (!Path.GetFileName(f).ToLowerInvariant().StartsWith("uninstall"))
                                        exes.Add(f);
                                }
                            }
                        }
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch { }
            return exes;
        }

        /// <summary>
        /// Locks ONLY Antigravity IDE in Windows Firewall (0-byte outbound guarantee) while leaving Chrome,
        /// games, and all other apps 100% free to use the user's real local IP.
        /// </summary>
        public static bool EngageAntigravityOnlyLock()
        {
            lock (LockObj)
            {
                _isAntigravityOnlyLocked = true;

                if (!IsAdministrator())
                {
                    _lastError = "Sin Admin: Antigravity se bloqueará por cierre instantáneo de proceso (eleva para bloqueo Firewall).";
                    return false;
                }

                try
                {
                    Type policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
                    Type ruleType = Type.GetTypeFromProgID("HNetCfg.FWRule");
                    if (policyType == null || ruleType == null) return false;

                    dynamic fwPolicy = Activator.CreateInstance(policyType);
                    dynamic rules = fwPolicy.Rules;

                    HashSet<string> agyExes = GetAntigravityExecutables();
                    foreach (string exePath in agyExes)
                    {
                        if (_agyBlockedPaths.Contains(exePath))
                            continue;

                        string ruleName = AgyRulePrefix + ShortHash(exePath);
                        dynamic rule = Activator.CreateInstance(ruleType);
                        rule.Name = ruleName;
                        rule.Description = "IPLeak Guard: Bloquea Antigravity IDE mientras navegas con tu IP local fuera de USA";
                        rule.ApplicationName = exePath;
                        rule.Grouping = AgyRuleGroup;
                        rule.Protocol = NET_FW_IP_PROTOCOL_ANY;
                        rule.Direction = NET_FW_RULE_DIR_OUT;
                        rule.Action = NET_FW_ACTION_BLOCK;
                        rule.Profiles = NET_FW_PROFILE2_ALL;
                        rule.Enabled = true;

                        rules.Add(rule);
                        _agyBlockedPaths.Add(exePath);
                    }

                    _lastError = "";
                    return true;
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    return false;
                }
            }
        }

        /// <summary>
        /// Removes the Antigravity-only Firewall block rules once USA VPN protection is restored.
        /// </summary>
        public static bool ReleaseAntigravityOnlyLock()
        {
            lock (LockObj)
            {
                _isAntigravityOnlyLocked = false;
                _agyBlockedPaths.Clear();

                if (!IsAdministrator()) return false;

                try
                {
                    Type policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
                    if (policyType == null) return false;

                    dynamic fwPolicy = Activator.CreateInstance(policyType);
                    dynamic rules = fwPolicy.Rules;

                    List<string> toRemove = new List<string>();
                    foreach (dynamic rule in rules)
                    {
                        try
                        {
                            string name = rule.Name as string;
                            if (!string.IsNullOrEmpty(name) && name.StartsWith(AgyRulePrefix, StringComparison.OrdinalIgnoreCase))
                            {
                                toRemove.Add(name);
                            }
                        }
                        catch { }
                    }

                    foreach (string name in toRemove)
                    {
                        try { rules.Remove(name); } catch { }
                    }

                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        public static bool EngageLockdown(string reason)
        {
            lock (LockObj)
            {
                if (!string.IsNullOrEmpty(reason))
                    _lockReason = reason;

                if (!_isLocked)
                {
                    _lockedSince = DateTime.Now;
                    _isLocked = true;
                }

                if (!IsAdministrator())
                {
                    _lastError = "Se requieren permisos de Administrador para bloquear el Firewall.";
                    return false;
                }

                try
                {
                    Type policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
                    Type ruleType = Type.GetTypeFromProgID("HNetCfg.FWRule");
                    if (policyType == null || ruleType == null)
                    {
                        _lastError = "Servicio de Firewall de Windows no disponible.";
                        return false;
                    }

                    dynamic fwPolicy = Activator.CreateInstance(policyType);
                    dynamic rules = fwPolicy.Rules;

                    HashSet<string> targetExes = CollectAllTargetExecutables();

                    foreach (string exePath in targetExes)
                    {
                        if (_blockedExePaths.Contains(exePath))
                            continue;

                        string ruleName = GlobalRulePrefix + ShortHash(exePath);
                        dynamic rule = Activator.CreateInstance(ruleType);
                        rule.Name = ruleName;
                        rule.Description = "Bloqueo de emergencia IPLeak Guard para proteger tu IP real";
                        rule.ApplicationName = exePath;
                        rule.Grouping = GlobalRuleGroup;
                        rule.Protocol = NET_FW_IP_PROTOCOL_ANY;
                        rule.Direction = NET_FW_RULE_DIR_OUT;
                        rule.Action = NET_FW_ACTION_BLOCK;
                        rule.Profiles = NET_FW_PROFILE2_ALL;
                        rule.Enabled = true;

                        rules.Add(rule);
                        _blockedExePaths.Add(exePath);

                        string fileName = Path.GetFileName(exePath);
                        if (!string.IsNullOrEmpty(fileName) &&
                            _sampleBlockedNames.Count < 6 &&
                            !_sampleBlockedNames.Contains(fileName))
                        {
                            _sampleBlockedNames.Add(fileName);
                        }
                    }

                    _lastError = "";
                    return true;
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    return false;
                }
            }
        }

        public static void SyncNewlyLaunchedProcesses()
        {
            if (!_isLocked) return;
            EngageLockdown(null);
        }

        public static bool ReleaseLockdown()
        {
            lock (LockObj)
            {
                _isLocked = false;
                _lockReason = "";
                _blockedExePaths.Clear();
                _sampleBlockedNames.Clear();

                if (!IsAdministrator())
                    return false;

                try
                {
                    Type policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
                    if (policyType == null) return false;

                    dynamic fwPolicy = Activator.CreateInstance(policyType);
                    dynamic rules = fwPolicy.Rules;

                    List<string> toRemove = new List<string>();
                    foreach (dynamic rule in rules)
                    {
                        try
                        {
                            string name = rule.Name as string;
                            if (!string.IsNullOrEmpty(name) && name.StartsWith(GlobalRulePrefix, StringComparison.OrdinalIgnoreCase))
                            {
                                toRemove.Add(name);
                            }
                        }
                        catch { }
                    }

                    foreach (string name in toRemove)
                    {
                        try { rules.Remove(name); } catch { }
                    }

                    _lastError = "";
                    return true;
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    return false;
                }
            }
        }

        public static void ReleaseAllRulesOnExit()
        {
            ReleaseLockdown();
            ReleaseAntigravityOnlyLock();
        }

        private static HashSet<string> CollectAllTargetExecutables()
        {
            HashSet<string> result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string selfExe = "";
            try { selfExe = Process.GetCurrentProcess().MainModule.FileName; } catch { }

            // Always include all Antigravity binaries in Global Lockdown too!
            foreach (string agyExe in GetAntigravityExecutables())
            {
                result.Add(agyExe);
            }

            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string progFiles86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);

            string[] knownTargets = new string[]
            {
                Path.Combine(progFiles, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(progFiles86, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(progFiles, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(progFiles86, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(progFiles, @"Mozilla Firefox\firefox.exe"),
                Path.Combine(progFiles, @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                Path.Combine(localApp, @"Programs\Opera\opera.exe"),
                Path.Combine(localApp, @"Programs\Opera GX\opera.exe"),
                Path.Combine(sys32, "curl.exe"),
                Path.Combine(sys32, "ping.exe"),
                Path.Combine(sys32, @"WindowsPowerShell\v1.0\powershell.exe")
            };

            foreach (string candidate in knownTargets)
            {
                if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate) && !IsWhitelisted(candidate, selfExe))
                {
                    result.Add(candidate);
                }
            }

            Process[] procs = Process.GetProcesses();
            foreach (Process p in procs)
            {
                try
                {
                    if (p.Id <= 4) continue;
                    string exe = GetProcessImagePathFast(p.Id);
                    if (string.IsNullOrEmpty(exe)) continue;
                    if (!File.Exists(exe)) continue;
                    if (IsWhitelisted(exe, selfExe)) continue;

                    result.Add(exe);
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }

            return result;
        }

        private static bool IsWhitelisted(string exePath, string selfExe)
        {
            if (string.IsNullOrEmpty(exePath)) return true;

            if (!string.IsNullOrEmpty(selfExe) && string.Equals(exePath, selfExe, StringComparison.OrdinalIgnoreCase))
                return true;

            string lower = exePath.ToLowerInvariant();
            string fileName = Path.GetFileName(lower);

            if (lower.Contains(@"\proton\vpn\") ||
                fileName.StartsWith("protonvpn") ||
                fileName == "openvpn.exe" ||
                fileName == "wireguard.exe" ||
                lower.Contains(@"\wireguard\") ||
                lower.Contains(@"\openvpn\"))
            {
                return true;
            }

            string sysRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant();
            if (lower.StartsWith(sysRoot + @"\system32\") || lower.StartsWith(sysRoot + @"\"))
            {
                switch (fileName)
                {
                    case "svchost.exe":
                    case "services.exe":
                    case "lsass.exe":
                    case "lsm.exe":
                    case "wininit.exe":
                    case "winlogon.exe":
                    case "csrss.exe":
                    case "smss.exe":
                    case "dwm.exe":
                    case "sihost.exe":
                    case "fontdrvhost.exe":
                    case "taskhostw.exe":
                    case "conhost.exe":
                    case "dllhost.exe":
                    case "spoolsv.exe":
                    case "audiodg.exe":
                    case "wlanext.exe":
                    case "dashost.exe":
                    case "wudfhost.exe":
                    case "runtimebroker.exe":
                    case "ctfmon.exe":
                        return true;
                }
            }

            return false;
        }

        private static string GetProcessImagePathFast(int pid)
        {
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return "";
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageName(hProc, 0, sb, ref size))
                {
                    return sb.ToString(0, size);
                }
                return "";
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        private static string ShortHash(string input)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(input.ToLowerInvariant()));
                StringBuilder sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++)
                    sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
