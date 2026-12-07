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

            ServicePointManager.DefaultConnectionLimit = 20;
            ServicePointManager.Expect100Continue = false;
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

            if (arg0 == "--install-desktop")
            {
                WidgetForm.EnsureStartupEnabled();
                WidgetForm.CreateDesktopShortcutStatic(Application.ExecutablePath);
                Console.WriteLine("STARTUP_ENABLED=" + WidgetForm.IsStartupEnabled());
                Console.WriteLine("IS_ADMIN=" + KillSwitchManager.IsAdministrator());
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
    }
}
