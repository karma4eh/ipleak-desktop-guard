using System;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace IPLeakWidget
{
    static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            try
            {
                ServicePointManager.SecurityProtocol =
                    (SecurityProtocolType)3072 |
                    (SecurityProtocolType)12288;
            }
            catch
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            }

            ServicePointManager.DefaultConnectionLimit = 32;
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.UseNagleAlgorithm = false;
            ServicePointManager.DnsRefreshTimeout = 5000;

            string arg0 = (args != null && args.Length > 0) ? args[0] : "";

            if (arg0 == "--restore-network")
            {
                if (!KillSwitchManager.IsAdministrator())
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = Application.ExecutablePath,
                            Arguments = "--restore-network",
                            Verb = "runas",
                            UseShellExecute = true
                        });
                    }
                    catch { }
                    return;
                }
                bool ok = KillSwitchManager.RestoreNetworkNow();
                Console.WriteLine("RESTORE_NETWORK=" + ok);
                return;
            }

            if (arg0 == "--export-screenshots")
            {
                try { SetProcessDPIAware(); } catch { }
                string outDir = (args != null && args.Length > 1)
                    ? args[1]
                    : System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets");
                ScreenshotExporter.ExportAll(outDir);
                Console.WriteLine("EXPORTED_SCREENSHOTS=" + outDir);
                return;
            }

            if (arg0 == "--test-alert-buttons")
            {
                using (WidgetForm wf = new WidgetForm(true))
                {
                    var lines = wf.RunAlertButtonSelfTest();
                    bool all = true;
                    foreach (string l in lines) { Console.WriteLine(l); if (l.StartsWith("[FAIL]")) all = false; }
                    Console.WriteLine("OVERALL=" + (all ? "ALL_TESTS_PASSED" : "SOME_TESTS_FAILED"));
                }
                return;
            }

            if (arg0 == "--install-desktop")
            {
                WidgetForm.EnsureStartupEnabled();
                WidgetForm.CreateDesktopShortcutStatic(Application.ExecutablePath);
                Console.WriteLine("STARTUP_ENABLED=" + WidgetForm.IsStartupEnabled());
                Console.WriteLine("IS_ADMIN=" + KillSwitchManager.IsAdministrator());
                return;
            }

            if (arg0 == "--export-screenshots")
            {
                try { SetProcessDPIAware(); } catch { }
                string outDir = (args != null && args.Length > 1)
                    ? args[1]
                    : System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..\\assets");
                ScreenshotExporter.ExportAll(outDir);
                Console.WriteLine("EXPORTED_SCREENSHOTS=" + System.IO.Path.GetFullPath(outDir));
                return;
            }

            if (arg0 == "--self-test")
            {
                string tun;
                bool tunUp = LeakScanner.IsLocalVpnTunnelActive(out tun);
                ScanReport r = LeakScanner.RunFullScanAsync(true, null, CancellationToken.None).GetAwaiter().GetResult();
                long memMb = Process.GetCurrentProcess().PrivateMemorySize64 / (1024 * 1024);
                Console.WriteLine("IS_ADMIN=" + KillSwitchManager.IsAdministrator());
                Console.WriteLine("TUNNEL_UP=" + tunUp + " (" + tun + ")");
                Console.WriteLine("USA_COMPLIANT=" + r.IsUsaCompliant);
                Console.WriteLine("STATUS=" + r.StatusTitle + " | " + r.StatusSubtitle);
                Console.WriteLine("IPV4=" + r.Ipv4.Ip + " [" + r.Ipv4.CountryCode + "]");
                Console.WriteLine("PRIVATE_RAM_MB=" + memMb);
                return;
            }

            if (arg0 == "--test-suite" || arg0 == "--test-and-relaunch")
            {
                RunAutomatedVerificationSuite();
                if (arg0 == "--test-and-relaunch")
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = Application.ExecutablePath,
                            Arguments = "--force-elevated",
                            UseShellExecute = false
                        });
                    }
                    catch { }
                }
                return;
            }

            // Auto-elevate to Administrator so Windows Firewall Kill Switch has full authority to block all processes!
            if (!KillSwitchManager.IsAdministrator() &&
                arg0 != "--no-elevate" &&
                arg0 != "--force-elevated" &&
                arg0 != "--from-task")
            {
                // 1. Try silent launch via our pre-registered highest-privilege Scheduled Task if present
                try
                {
                    ProcessStartInfo taskPsi = new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = "/Run /TN \"" + WidgetForm.ScheduledTaskName + "\"",
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using (Process tp = Process.Start(taskPsi))
                    {
                        if (tp != null && tp.WaitForExit(2500) && tp.ExitCode == 0)
                        {
                            return;
                        }
                    }
                }
                catch { }

                // 2. Otherwise request standard UAC Administrator elevation once
                try
                {
                    ProcessStartInfo uacPsi = new ProcessStartInfo
                    {
                        FileName = Application.ExecutablePath,
                        Arguments = "--force-elevated",
                        Verb = "runas",
                        UseShellExecute = true
                    };
                    Process.Start(uacPsi);
                    return;
                }
                catch
                {
                    // User declined UAC — fall through and run in non-admin monitor mode with yellow 'DAR ADMIN' badge
                }
            }

            // If starting elevated (--from-task or --force-elevated), cleanly replace any older running IPLeakWidget instance
            if (KillSwitchManager.IsAdministrator() && (arg0 == "--from-task" || arg0 == "--force-elevated" || arg0 == "--replace"))
            {
                try
                {
                    int myPid = Process.GetCurrentProcess().Id;
                    foreach (Process p in Process.GetProcesses())
                    {
                        try
                        {
                            if (p.Id != myPid && p.ProcessName.StartsWith("IPLeakWidget", StringComparison.OrdinalIgnoreCase))
                            {
                                p.Kill();
                                p.WaitForExit(1500);
                            }
                        }
                        catch { }
                        finally { try { p.Dispose(); } catch { } }
                    }
                    string prevFile = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IPLeakWidget.prev.exe");
                    if (System.IO.File.Exists(prevFile))
                        System.IO.File.Delete(prevFile);

                    string testFlag = System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "IPLeakDesktopGuard",
                        "run_testsuite_once.flag");
                    if (System.IO.File.Exists(testFlag))
                    {
                        try { System.IO.File.Delete(testFlag); } catch { }
                        RunAutomatedVerificationSuite();
                    }
                }
                catch { }
            }

            bool createdNew = false;
            Mutex mutex = null;
            int attempts = (arg0 == "--force-elevated" || arg0 == "--from-task" || arg0 == "--replace") ? 15 : 1;
            for (int i = 0; i < attempts; i++)
            {
                mutex = new Mutex(true, "Local\\IPLeakDesktopWidget_SingleInstance_v1", out createdNew);
                if (createdNew) break;
                mutex.Dispose();
                mutex = null;
                if (i + 1 < attempts) Thread.Sleep(200);
            }

            if (!createdNew || mutex == null)
            {
                return;
            }

            using (mutex)
            {
                try { SetProcessDPIAware(); } catch { }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new WidgetForm());
            }
        }

        private static void RunAutomatedVerificationSuite()
        {
            System.Text.StringBuilder log = new System.Text.StringBuilder();
            string reportDir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "IPLeakDesktopGuard");
            System.IO.Directory.CreateDirectory(reportDir);
            string reportFile = System.IO.Path.Combine(reportDir, "test_suite_report.txt");

            bool allPassed = true;
            Action<string, bool, string> record = (name, ok, detail) =>
            {
                if (!ok) allPassed = false;
                string line = (ok ? "[PASS] " : "[FAIL] ") + name + " -> " + detail;
                log.AppendLine(line);
                Console.WriteLine(line);
            };

            try
            {
                bool isAdmin = KillSwitchManager.IsAdministrator();
                record("1. Privilegios Admin", isAdmin, "IsAdmin=" + isAdmin);

                string tun;
                bool tunUp = LeakScanner.IsLocalVpnTunnelActive(out tun);
                record("2. Detección Túnel VPN", tunUp, "Adapter=" + tun);

                var agyBins = KillSwitchManager.GetAntigravityExecutables(true);
                bool agyRunning = KillSwitchManager.IsAntigravityCurrentlyRunning();
                record("3. Detección Antigravity IDE", agyBins.Count >= 2, "BinsFound=" + agyBins.Count + ", Running=" + agyRunning);

                IpDetails baseIp = LeakScanner.QuickCheckIpv4Async().GetAwaiter().GetResult();
                record("4. Chequeo Rápido IPv4 Base", baseIp.Reachable && baseIp.CountryCode == "US",
                    baseIp.Ip + " [" + baseIp.CountryCode + "] " + baseIp.IspName);

                if (isAdmin)
                {
                    try
                    {
                        bool locked = KillSwitchManager.EngageLockdownInternal("Automated Live Test", true);
                        record("5. Activar Bloqueo Firewall", locked && KillSwitchManager.IsLocked,
                            "BlockedApps=" + KillSwitchManager.BlockedAppsCount);

                        // Test that a regular non-whitelisted system process (curl.exe) IS genuinely blocked!
                        bool curlBlocked = ProbeCurlBlocked();
                        record("6. Bloqueo Real de Otros Procesos (curl.exe)", curlBlocked,
                            curlBlocked ? "curl.exe bloqueado correctamente (0 acceso)" : "ERROR: curl.exe logró salir");

                        // CRITICAL TEST: While Firewall Lockdown IS ACTIVE, can IPLeakWidget resolve DNS and detect USA VPN?!
                        LeakScanner.FlushOsDnsCache();
                        Stopwatch sw = Stopwatch.StartNew();
                        IpDetails recoveryQuick = LeakScanner.QuickCheckIpv4Async().GetAwaiter().GetResult();
                        sw.Stop();
                        bool fastRecoveryOk = recoveryQuick.Reachable &&
                                              string.Equals(recoveryQuick.CountryCode, "US", StringComparison.OrdinalIgnoreCase);
                        record("7. Detección Rápida USA DURANTE Bloqueo Activo", fastRecoveryOk,
                            "Tiempo=" + sw.ElapsedMilliseconds + "ms, IP=" + recoveryQuick.Ip + " [" + recoveryQuick.CountryCode + "]");

                        ScanReport fullDuringLock = LeakScanner.RunFullScanAsync(true, null, CancellationToken.None).GetAwaiter().GetResult();
                        bool fullSafeDuringLock = fullDuringLock.Ipv4.Reachable &&
                                                  fullDuringLock.IsUsaCompliant &&
                                                  fullDuringLock.Level != LeakLevel.Leak;
                        record("8. Auditoría Completa (DNS+STUN) DURANTE Bloqueo", fullSafeDuringLock,
                            fullDuringLock.StatusTitle + " | STUN=" + fullDuringLock.Stun.PublicUdpIp + " | DNS=" + fullDuringLock.DnsServers.Count);
                    }
                    finally
                    {
                        bool unlocked = KillSwitchManager.RestoreNetworkNow();
                        record("9. Desbloqueo y Restauración Automática", unlocked && !KillSwitchManager.IsLocked,
                            "IsLocked=" + KillSwitchManager.IsLocked);
                    }

                    bool curlRestored = !ProbeCurlBlocked();
                    record("10. Verificación Internet Restaurado (curl.exe)", curlRestored,
                        curlRestored ? "curl.exe volvió a tener internet normal" : "ERROR: curl.exe sigue sin acceso");
                }

                log.AppendLine("OVERALL=" + (allPassed ? "ALL_TESTS_PASSED" : "SOME_TESTS_FAILED"));
                Console.WriteLine("OVERALL=" + (allPassed ? "ALL_TESTS_PASSED" : "SOME_TESTS_FAILED"));
            }
            catch (Exception ex)
            {
                KillSwitchManager.RestoreNetworkNow();
                log.AppendLine("EXCEPTION=" + ex.ToString());
                Console.WriteLine("EXCEPTION=" + ex.Message);
            }
            finally
            {
                System.IO.File.WriteAllText(reportFile, log.ToString(), System.Text.Encoding.UTF8);
            }
        }

        private static bool ProbeCurlBlocked()
        {
            try
            {
                string curlPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "curl.exe");
                if (!System.IO.File.Exists(curlPath)) return true;

                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = curlPath,
                    Arguments = "-s -I -m 3 https://1.1.1.1",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process p = Process.Start(psi))
                {
                    if (!p.WaitForExit(4000))
                    {
                        try { p.Kill(); } catch { }
                        return true;
                    }
                    return p.ExitCode != 0;
                }
            }
            catch
            {
                return true;
            }
        }
    }
}
