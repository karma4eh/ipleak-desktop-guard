using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace IPLeakWidget
{
    /// <summary>
    /// Windows Defender Firewall controller (HNetCfg.FwPolicy2 COM API).
    ///
    /// Global lockdown model (v1.1, real fail-closed):
    ///   1. ALLOW rules for the VPN client binaries (installed under Program Files only) and this widget.
    ///   2. DefaultOutboundAction = BLOCK on Domain/Private/Public profiles, so ANY process
    ///      (including ones launched later and svchost-hosted services) is blocked unless allowed.
    ///   3. Explicit BLOCK rules for every running user process, because explicit block rules
    ///      override pre-existing third-party ALLOW rules.
    ///   The previous default outbound actions are persisted to %ProgramData% so the network can be
    ///   restored after a crash (startup recovery or "IPLeakWidget.exe --restore-network").
    ///
    /// Antigravity-only model ("Mi IP Local"): explicit BLOCK rules for Antigravity IDE binaries only.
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

        private const string BlockPrefix = "IPLeakGuard_Block_";
        private const string AllowPrefix = "IPLeakGuard_Allow_";
        private const string GlobalGroup = "IPLeakGuard_KillSwitch";
        private const string AgyPrefix = "IPLeakGuard_AgyOnly_";
        private const string AgyGroup = "IPLeakGuard_AntigravityGuard";

        private const int NET_FW_RULE_DIR_OUT = 2;
        private const int NET_FW_ACTION_BLOCK = 0;
        private const int NET_FW_ACTION_ALLOW = 1;
        private const int NET_FW_IP_PROTOCOL_TCP = 6;
        private const int NET_FW_IP_PROTOCOL_UDP = 17;
        private const int NET_FW_IP_PROTOCOL_ANY = 256;
        private const int NET_FW_PROFILE2_ALL = 0x7FFFFFFF;
        private static readonly int[] Profiles = new int[] { 1, 2, 4 }; // Domain, Private, Public

        private static readonly object LockObj = new object();
        private static bool _isLocked = false;
        private static bool _isAgyLocked = false;
        private static string _lockReason = "";
        private static DateTime _lockedSince = DateTime.MinValue;
        private static readonly HashSet<string> _blockedExePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _allowedExePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _agyBlockedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> _sampleBlockedNames = new List<string>();
        private static HashSet<string> _agyExeCache = null;
        private static List<ProtectedAppEntry> _configuredApps = new List<ProtectedAppEntry>();
        private static string _lastError = "";
        private static bool? _isAdminCache = null;

        private static string StateDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "IPLeakDesktopGuard"); }
        }

        private static string StateFile
        {
            get { return Path.Combine(StateDir, "lockdown.state"); }
        }

        public static bool IsLocked { get { return _isLocked; } }
        public static bool IsAntigravityFirewallRuleActive { get { return _isAgyLocked; } }
        public static string LockReason { get { return _lockReason; } }
        public static DateTime LockedSince { get { return _lockedSince; } }
        public static string LastError { get { return _lastError; } }
        public static bool HasPendingCrashState { get { return File.Exists(StateFile); } }

        public static int BlockedAppsCount
        {
            get { lock (LockObj) { return _blockedExePaths.Count; } }
        }

        public static int BlockedAntigravityBinsCount
        {
            get { lock (LockObj) { return _agyBlockedPaths.Count; } }
        }

        public static string BlockedAppsPreview
        {
            get
            {
                lock (LockObj)
                {
                    if (_sampleBlockedNames.Count == 0) return "Salida bloqueada por defecto para todo el sistema";
                    return string.Join(", ", _sampleBlockedNames.ToArray());
                }
            }
        }

        public static bool IsAdministrator()
        {
            if (_isAdminCache.HasValue) return _isAdminCache.Value;
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    _isAdminCache = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                _isAdminCache = false;
            }
            return _isAdminCache.Value;
        }

        // ------------------------------------------------------------------
        // Global fail-closed lockdown
        // ------------------------------------------------------------------

        /// <summary>
        /// Engages the global lockdown. Returns true ONLY if the firewall is really enforcing it.
        /// IsLocked is never set to true without admin rights (no false sense of security).
        /// </summary>
        public static bool EngageLockdown(string reason)
        {
            return EngageLockdownInternal(reason, false);
        }

        public static bool EngageLockdownInternal(string reason, bool keepIdeAliveForSelfTest)
        {
            lock (LockObj)
            {
                if (!string.IsNullOrEmpty(reason)) _lockReason = reason;

                if (!IsAdministrator())
                {
                    _lastError = "Sin permisos de Administrador: el Firewall NO está bloqueando el tráfico.";
                    return false;
                }

                try
                {
                    object policy = CreatePolicy();
                    if (policy == null)
                    {
                        _lastError = "Servicio de Firewall de Windows no disponible.";
                        return false;
                    }
                    dynamic rules = ((dynamic)policy).Rules;

                    if (!_isLocked)
                    {
                        SaveDefaultOutboundStateIfMissing(policy);
                        RemoveRulesWithPrefix(policy, BlockPrefix);
                        RemoveRulesWithPrefix(policy, AllowPrefix);

                        // Allow rules first, so the VPN tunnel, DNS resolution, and widget checks work reliably.
                        foreach (string exe in CollectWhitelistExecutables())
                        {
                            if (_allowedExePaths.Contains(exe)) continue;
                            AddRule(rules, AllowPrefix, exe, NET_FW_ACTION_ALLOW, GlobalGroup,
                                "IPLeak Guard: permite reconexión VPN y verificación de estado");
                            _allowedExePaths.Add(exe);
                        }

                        if (keepIdeAliveForSelfTest)
                        {
                            foreach (string agy in GetAntigravityExecutables(false))
                            {
                                if (_allowedExePaths.Contains(agy)) continue;
                                AddRule(rules, AllowPrefix, agy, NET_FW_ACTION_ALLOW, GlobalGroup, "SelfTest temporary allow");
                                _allowedExePaths.Add(agy);
                            }
                        }

                        AddCoreTunnelAndDnsAllowRules(rules);

                        SetDefaultOutbound(policy, NET_FW_ACTION_BLOCK);
                        _isLocked = true;
                        _lockedSince = DateTime.Now;
                    }

                    HashSet<string> targets = CollectAllTargetExecutables();
                    if (keepIdeAliveForSelfTest)
                    {
                        foreach (string agy in GetAntigravityExecutables(false))
                            targets.Remove(agy);
                    }
                    AddBlockRulesForTargets(rules, targets);
                    _lastError = "";
                    return true;
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    return _isLocked;
                }
            }
        }

        /// <summary>
        /// Adds explicit block rules for processes launched after the lockdown started.
        /// Safe to call from a background thread.
        /// </summary>
        public static void SyncNewlyLaunchedProcesses()
        {
            if (!_isLocked || !IsAdministrator()) return;
            lock (LockObj)
            {
                if (!_isLocked) return;
                try
                {
                    object policy = CreatePolicy();
                    if (policy == null) return;
                    dynamic rules = ((dynamic)policy).Rules;
                    AddBlockRulesForTargets(rules, CollectRunningTargetExecutables());
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                }
            }
        }

        public static bool ReleaseLockdown()
        {
            lock (LockObj)
            {
                _isLocked = false;
                _lockReason = "";
                _blockedExePaths.Clear();
                _allowedExePaths.Clear();
                _sampleBlockedNames.Clear();

                if (!IsAdministrator()) return false;

                try
                {
                    object policy = CreatePolicy();
                    if (policy == null) return false;
                    RestoreDefaultOutboundState(policy);
                    RemoveRulesWithPrefix(policy, BlockPrefix);
                    RemoveRulesWithPrefix(policy, AllowPrefix);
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
        /// Emergency restore used by "--restore-network" and on exit: removes every IPLeakGuard rule
        /// and restores the original default outbound action.
        /// </summary>
        public static bool RestoreNetworkNow()
        {
            bool a = ReleaseLockdown();
            bool b = ReleaseAntigravityOnlyLock();
            return a && b;
        }

        public static void ReleaseAllRulesOnExit()
        {
            RestoreNetworkNow();
        }

        public static void SetConfiguredProtectedApps(List<ProtectedAppEntry> apps)
        {
            lock (LockObj)
            {
                _configuredApps = new List<ProtectedAppEntry>();
                if (apps != null)
                {
                    foreach (ProtectedAppEntry a in apps)
                    {
                        if (a != null)
                        {
                            _configuredApps.Add(new ProtectedAppEntry
                            {
                                Name = a.Name ?? "",
                                ProcessName = a.ProcessName ?? "",
                                ExecutablePath = a.ExecutablePath ?? "",
                                FolderPath = a.FolderPath ?? "",
                                Enabled = a.Enabled,
                                TerminateOnBlock = a.TerminateOnBlock
                            });
                        }
                    }
                }
                _agyExeCache = null;
            }
        }

        public static string GetProtectedAppsSummary()
        {
            lock (LockObj)
            {
                List<string> names = new List<string>();
                foreach (ProtectedAppEntry a in _configuredApps)
                {
                    if (a.Enabled && !string.IsNullOrEmpty(a.Name))
                        names.Add(a.Name);
                }
                if (names.Count == 0) return "Ninguna app seleccionada";
                if (names.Count == 1) return names[0] + " sellado";
                return names.Count + " apps (" + names[0] + "...)";
            }
        }

        public static int EnabledProtectedAppsCount
        {
            get
            {
                lock (LockObj)
                {
                    int c = 0;
                    foreach (ProtectedAppEntry a in _configuredApps)
                        if (a.Enabled) c++;
                    return c;
                }
            }
        }

        // ------------------------------------------------------------------
        // Protected Apps guard (generic per-app isolation)
        // ------------------------------------------------------------------

        public static bool EngageAntigravityOnlyLock()
        {
            lock (LockObj)
            {
                _isAgyLocked = true;
                if (!IsAdministrator())
                {
                    _lastError = "Sin Admin: las apps protegidas solo se cierran por proceso (sin regla de Firewall).";
                    return false;
                }

                try
                {
                    object policy = CreatePolicy();
                    if (policy == null) return false;

                    HashSet<string> targetExes = GetAntigravityExecutables(true);
                    RemoveRulesWithPrefix(policy, AgyPrefix);
                    _agyBlockedPaths.Clear();

                    if (targetExes.Count == 0)
                    {
                        _lastError = "";
                        return true;
                    }

                    dynamic rules = ((dynamic)policy).Rules;
                    foreach (string exePath in targetExes)
                    {
                        AddRule(rules, AgyPrefix, exePath, NET_FW_ACTION_BLOCK, AgyGroup,
                            "IPLeak Guard: bloquea aplicación protegida mientras navegas con tu IP local");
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

        public static bool ReleaseAntigravityOnlyLock()
        {
            lock (LockObj)
            {
                _isAgyLocked = false;
                _agyBlockedPaths.Clear();
                if (!IsAdministrator()) return false;
                try
                {
                    object policy = CreatePolicy();
                    if (policy == null) return false;
                    RemoveRulesWithPrefix(policy, AgyPrefix);
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        public static bool IsAntigravityCurrentlyRunning()
        {
            List<Process> list = GetAntigravityProcesses();
            bool any = list.Count > 0;
            foreach (Process p in list) { try { p.Dispose(); } catch { } }
            return any;
        }

        /// <summary>
        /// Closes Antigravity IDE. When graceful=true it first asks the main window to close
        /// (so the IDE can save state) and only force-kills after the grace period.
        /// The firewall rule is applied BEFORE this is called, so no traffic leaks during the grace period.
        /// </summary>
        public static bool TerminateAntigravityProcesses(bool graceful, int graceMs)
        {
            List<Process> targets = GetAntigravityProcesses();
            if (targets.Count == 0) return false;

            try
            {
                if (graceful)
                {
                    foreach (Process p in targets)
                    {
                        try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
                    }
                    DateTime deadline = DateTime.Now.AddMilliseconds(graceMs);
                    while (DateTime.Now < deadline)
                    {
                        bool allExited = true;
                        foreach (Process p in targets)
                        {
                            try { if (!p.HasExited) { allExited = false; break; } } catch { }
                        }
                        if (allExited) break;
                        System.Threading.Thread.Sleep(250);
                    }
                }

                foreach (Process p in targets)
                {
                    try { if (!p.HasExited) p.Kill(); } catch { }
                }

                // Always run taskkill /T fallback if any process survived (e.g., multi-process Electron trees)
                try
                {
                    HashSet<string> survivingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Process p in targets)
                    {
                        try
                        {
                            if (!p.HasExited)
                                survivingNames.Add(p.ProcessName + ".exe");
                        }
                        catch { }
                    }
                    foreach (string img in survivingNames)
                    {
                        using (Process tk = Process.Start(new ProcessStartInfo
                        {
                            FileName = "taskkill.exe",
                            Arguments = "/F /IM \"" + img + "\" /T",
                            CreateNoWindow = true,
                            UseShellExecute = false
                        }))
                        {
                            if (tk != null) tk.WaitForExit(1500);
                        }
                    }
                }
                catch { }
            }
            finally
            {
                foreach (Process p in targets) { try { p.Dispose(); } catch { } }
            }
            return true;
        }

        public static bool TerminateAntigravityProcesses()
        {
            return TerminateAntigravityProcesses(false, 0);
        }

        private static List<Process> GetAntigravityProcesses()
        {
            List<Process> result = new List<Process>();
            List<ProtectedAppEntry> snapshot;
            lock (LockObj)
            {
                snapshot = new List<ProtectedAppEntry>(_configuredApps);
            }

            if (snapshot.Count == 0) return result;

            HashSet<string> targetProcNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> targetExePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> targetFolders = new List<string>();

            foreach (ProtectedAppEntry app in snapshot)
            {
                if (!app.Enabled || !app.TerminateOnBlock) continue;
                if (!string.IsNullOrEmpty(app.ProcessName))
                {
                    string pn = app.ProcessName.Trim();
                    if (pn.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        pn = pn.Substring(0, pn.Length - 4);
                    if (!string.IsNullOrEmpty(pn)) targetProcNames.Add(pn);
                }
                if (!string.IsNullOrEmpty(app.ExecutablePath))
                {
                    targetExePaths.Add(app.ExecutablePath.Trim());
                    string fn = Path.GetFileNameWithoutExtension(app.ExecutablePath.Trim());
                    if (!string.IsNullOrEmpty(fn)) targetProcNames.Add(fn);
                }
                if (!string.IsNullOrEmpty(app.FolderPath))
                {
                    string dir = app.FolderPath.Trim().TrimEnd('\\') + "\\";
                    if (!targetFolders.Contains(dir)) targetFolders.Add(dir);
                }
            }

            if (targetProcNames.Count == 0 && targetExePaths.Count == 0 && targetFolders.Count == 0)
                return result;

            int myPid = Process.GetCurrentProcess().Id;
            try
            {
                foreach (Process p in Process.GetProcesses())
                {
                    if (p.Id == myPid || p.Id <= 4) { p.Dispose(); continue; }
                    bool matched = false;
                    try
                    {
                        if (targetProcNames.Contains(p.ProcessName))
                        {
                            matched = true;
                        }
                        else if (targetExePaths.Count > 0 || targetFolders.Count > 0)
                        {
                            string path = GetProcessImagePathFast(p.Id);
                            if (!string.IsNullOrEmpty(path))
                            {
                                if (targetExePaths.Contains(path))
                                {
                                    matched = true;
                                }
                                else
                                {
                                    foreach (string folder in targetFolders)
                                    {
                                        if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                                        {
                                            matched = true;
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch { }

                    if (matched)
                        result.Add(p);
                    else
                        p.Dispose();
                }
            }
            catch { }
            return result;
        }

        public static HashSet<string> GetAntigravityExecutables(bool refresh)
        {
            if (_agyExeCache != null && !refresh) return _agyExeCache;

            HashSet<string> exes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<ProtectedAppEntry> snapshot;
            lock (LockObj)
            {
                snapshot = new List<ProtectedAppEntry>(_configuredApps);
            }

            try
            {
                List<string> roots = new List<string>();
                foreach (ProtectedAppEntry app in snapshot)
                {
                    if (!app.Enabled) continue;

                    if (!string.IsNullOrEmpty(app.ExecutablePath) && File.Exists(app.ExecutablePath))
                        exes.Add(app.ExecutablePath);

                    if (!string.IsNullOrEmpty(app.FolderPath) && Directory.Exists(app.FolderPath))
                        roots.Add(app.FolderPath);

                    if (!string.IsNullOrEmpty(app.ProcessName))
                    {
                        string pn = app.ProcessName.Trim();
                        if (pn.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            pn = pn.Substring(0, pn.Length - 4);
                        foreach (Process p in Process.GetProcessesByName(pn))
                        {
                            try
                            {
                                string path = GetProcessImagePathFast(p.Id);
                                if (!string.IsNullOrEmpty(path)) exes.Add(path);
                            }
                            catch { }
                            finally { try { p.Dispose(); } catch { } }
                        }
                    }
                }

                foreach (string root in roots)
                {
                    if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                    foreach (string f in Directory.GetFiles(root, "*.exe", SearchOption.AllDirectories))
                    {
                        if (!Path.GetFileName(f).StartsWith("uninstall", StringComparison.OrdinalIgnoreCase))
                            exes.Add(f);
                    }
                }
            }
            catch { }

            _agyExeCache = exes;
            return exes;
        }

        // ------------------------------------------------------------------
        // Target / whitelist discovery
        // ------------------------------------------------------------------

        private static HashSet<string> CollectAllTargetExecutables()
        {
            HashSet<string> result = CollectRunningTargetExecutables();
            foreach (string agy in GetAntigravityExecutables(false)) result.Add(agy);

            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string progFiles86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            string[] knownTargets = new string[]
            {
                Path.Combine(progFiles, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(progFiles86, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(progFiles, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(progFiles86, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(progFiles, @"Mozilla Firefox\firefox.exe"),
                Path.Combine(progFiles, @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                Path.Combine(localApp, @"Programs\Opera\opera.exe"),
                Path.Combine(localApp, @"Programs\Opera GX\opera.exe")
            };
            foreach (string candidate in knownTargets)
            {
                if (File.Exists(candidate)) result.Add(candidate);
            }
            return result;
        }

        private static HashSet<string> CollectRunningTargetExecutables()
        {
            HashSet<string> result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string selfExe = GetSelfExe();

            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id <= 4) continue;
                    string exe = GetProcessImagePathFast(p.Id);
                    if (string.IsNullOrEmpty(exe)) continue;
                    if (_blockedExePaths.Contains(exe)) continue;
                    if (IsWhitelisted(exe, selfExe)) continue;
                    result.Add(exe);
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            return result;
        }

        private static List<string> CollectWhitelistExecutables()
        {
            List<string> list = new List<string>();
            string selfExe = GetSelfExe();
            if (!string.IsNullOrEmpty(selfExe)) list.Add(selfExe);

            foreach (string dir in GetTrustedVpnDirectories())
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (string f in Directory.GetFiles(dir, "*.exe", SearchOption.AllDirectories))
                        list.Add(f);
                }
                catch { }
            }
            return list;
        }

        private static List<string> GetTrustedVpnDirectories()
        {
            // Only Program Files locations (admin-writable). In v1.0 any path containing "\proton\vpn\"
            // was whitelisted, so a user-writable fake folder could escape the Kill Switch.
            List<string> dirs = new List<string>();
            string[] bases = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            string[] vpnFolders = new string[] { @"Proton\VPN", "WireGuard", "OpenVPN", "Mullvad VPN" };
            foreach (string b in bases)
            {
                if (string.IsNullOrEmpty(b)) continue;
                foreach (string v in vpnFolders) dirs.Add(Path.Combine(b, v));
            }
            return dirs;
        }

        private static bool IsWhitelisted(string exePath, string selfExe)
        {
            if (string.IsNullOrEmpty(exePath)) return true;
            if (!string.IsNullOrEmpty(selfExe) && string.Equals(exePath, selfExe, StringComparison.OrdinalIgnoreCase))
                return true;

            foreach (string dir in GetTrustedVpnDirectories())
            {
                if (exePath.StartsWith(dir + @"\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            // Never create firewall BLOCK rules against Windows Defender / Windows Security binaries!
            // Blocking MsMpEng.exe / MpDefenderCoreService.exe triggers Defender's self-protection
            // signature (Behavior:Win32/WDBlockFirewallRule.P) and impairs OS antivirus cloud checks.
            string progDataDef = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows Defender");
            string pfDef = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender");
            string pfDefAtp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender Advanced Threat Protection");
            string pf86Def = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windows Defender");

            if (exePath.StartsWith(progDataDef + @"\", StringComparison.OrdinalIgnoreCase) ||
                exePath.StartsWith(pfDef + @"\", StringComparison.OrdinalIgnoreCase) ||
                exePath.StartsWith(pfDefAtp + @"\", StringComparison.OrdinalIgnoreCase) ||
                exePath.StartsWith(pf86Def + @"\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Core Windows processes: we don't add explicit block rules for them (that could break
            // DHCP / the desktop / Windows Security Health).
            string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (exePath.StartsWith(sys32 + @"\", StringComparison.OrdinalIgnoreCase))
            {
                switch (Path.GetFileName(exePath).ToLowerInvariant())
                {
                    case "svchost.exe":
                    case "services.exe":
                    case "lsass.exe":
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
                    case "audiodg.exe":
                    case "ctfmon.exe":
                    case "runtimebroker.exe":
                    case "securityhealthservice.exe":
                    case "securityhealthsystray.exe":
                    case "securityhealthhost.exe":
                    case "smartscreen.exe":
                        return true;
                }
            }
            return false;
        }

        // ------------------------------------------------------------------
        // Firewall COM helpers
        // ------------------------------------------------------------------

        private static object CreatePolicy()
        {
            Type policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            return policyType == null ? null : Activator.CreateInstance(policyType);
        }

        private static void AddBlockRulesForTargets(dynamic rules, IEnumerable<string> targets)
        {
            foreach (string exePath in targets)
            {
                if (_blockedExePaths.Contains(exePath)) continue;
                try
                {
                    AddRule(rules, BlockPrefix, exePath, NET_FW_ACTION_BLOCK, GlobalGroup,
                        "IPLeak Guard: bloqueo de emergencia para proteger tu IP real");
                    _blockedExePaths.Add(exePath);
                    string fileName = Path.GetFileName(exePath);
                    if (_sampleBlockedNames.Count < 6 && !_sampleBlockedNames.Contains(fileName))
                        _sampleBlockedNames.Add(fileName);
                }
                catch { }
            }
        }

        private static void AddCoreTunnelAndDnsAllowRules(dynamic rules)
        {
            string svchost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "svchost.exe");

            // 1. WireGuardNT / kernel tunnel transport uses "System" over UDP
            AddPortRule(rules, AllowPrefix + "sys_udp", "System", null, NET_FW_IP_PROTOCOL_UDP, null,
                "IPLeak Guard: transporte UDP del controlador de túnel VPN");

            // 2. Windows DNS Client (svchost / dnscache) on port 53 UDP & TCP + DHCP 67/68
            if (File.Exists(svchost))
            {
                AddPortRule(rules, AllowPrefix + "dns_udp", svchost, "dnscache", NET_FW_IP_PROTOCOL_UDP, "53",
                    "IPLeak Guard: resolución DNS UDP para reconexión y verificación");
                AddPortRule(rules, AllowPrefix + "dns_tcp", svchost, "dnscache", NET_FW_IP_PROTOCOL_TCP, "53",
                    "IPLeak Guard: resolución DNS TCP para reconexión y verificación");
                AddPortRule(rules, AllowPrefix + "dhcp_udp", svchost, null, NET_FW_IP_PROTOCOL_UDP, "67,68",
                    "IPLeak Guard: configuración DHCP de interfaz");
            }
        }

        private static void AddPortRule(dynamic rules, string ruleName, string appName, string serviceName, int protocol, string remotePorts, string description)
        {
            Type ruleType = Type.GetTypeFromProgID("HNetCfg.FWRule");
            dynamic rule = Activator.CreateInstance(ruleType);
            rule.Name = ruleName;
            rule.Description = description;
            if (!string.IsNullOrEmpty(appName)) rule.ApplicationName = appName;
            if (!string.IsNullOrEmpty(serviceName)) rule.serviceName = serviceName;
            rule.Grouping = GlobalGroup;
            rule.Protocol = protocol;
            if (!string.IsNullOrEmpty(remotePorts)) rule.RemotePorts = remotePorts;
            rule.Direction = NET_FW_RULE_DIR_OUT;
            rule.Action = NET_FW_ACTION_ALLOW;
            rule.Profiles = NET_FW_PROFILE2_ALL;
            rule.Enabled = true;
            rules.Add(rule);
        }

        private static void AddRule(dynamic rules, string prefix, string exePath, int action, string group, string description)
        {
            Type ruleType = Type.GetTypeFromProgID("HNetCfg.FWRule");
            dynamic rule = Activator.CreateInstance(ruleType);
            rule.Name = prefix + ShortHash(exePath);
            rule.Description = description;
            rule.ApplicationName = exePath;
            rule.Grouping = group;
            rule.Protocol = NET_FW_IP_PROTOCOL_ANY;
            rule.Direction = NET_FW_RULE_DIR_OUT;
            rule.Action = action;
            rule.Profiles = NET_FW_PROFILE2_ALL;
            rule.Enabled = true;
            rules.Add(rule);
        }

        private static void RemoveRulesWithPrefix(object policy, string prefix)
        {
            dynamic rules = ((dynamic)policy).Rules;
            List<string> toRemove = new List<string>();
            foreach (dynamic rule in rules)
            {
                try
                {
                    string name = rule.Name as string;
                    if (!string.IsNullOrEmpty(name) && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        toRemove.Add(name);
                }
                catch { }
            }
            foreach (string name in toRemove)
            {
                try { rules.Remove(name); } catch { }
            }
        }

        private static int GetDefaultOutbound(object policy, int profile)
        {
            object v = policy.GetType().InvokeMember("DefaultOutboundAction", BindingFlags.GetProperty, null, policy, new object[] { profile });
            return Convert.ToInt32(v);
        }

        private static void SetDefaultOutbound(object policy, int action)
        {
            foreach (int profile in Profiles)
            {
                policy.GetType().InvokeMember("DefaultOutboundAction", BindingFlags.SetProperty, null, policy, new object[] { profile, action });
            }
        }

        private static void SaveDefaultOutboundStateIfMissing(object policy)
        {
            // Never overwrite: if a previous session crashed while locked, the file holds the ORIGINAL values.
            if (File.Exists(StateFile)) return;
            Directory.CreateDirectory(StateDir);
            StringBuilder sb = new StringBuilder();
            foreach (int profile in Profiles)
                sb.Append(profile).Append('=').Append(GetDefaultOutbound(policy, profile)).Append(';');
            File.WriteAllText(StateFile, sb.ToString());
        }

        private static void RestoreDefaultOutboundState(object policy)
        {
            if (!File.Exists(StateFile)) return;
            try
            {
                string[] pairs = File.ReadAllText(StateFile).Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string pair in pairs)
                {
                    string[] kv = pair.Split('=');
                    if (kv.Length != 2) continue;
                    int profile = int.Parse(kv[0]);
                    int action = int.Parse(kv[1]);
                    policy.GetType().InvokeMember("DefaultOutboundAction", BindingFlags.SetProperty, null, policy, new object[] { profile, action });
                }
            }
            catch
            {
                // Corrupt state file: Windows' factory default for outbound is ALLOW.
                SetDefaultOutbound(policy, NET_FW_ACTION_ALLOW);
            }
            try { File.Delete(StateFile); } catch { }
        }

        private static string GetSelfExe()
        {
            try { return Process.GetCurrentProcess().MainModule.FileName; } catch { return ""; }
        }

        public static string GetProcessImagePathFast(int pid)
        {
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return "";
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(hProc, 0, sb, ref size) ? sb.ToString(0, size) : "";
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
                for (int i = 0; i < 8; i++) sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
