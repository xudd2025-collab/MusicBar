using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MusicBar
{
    internal static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [STAThread]
        private static void Main(string[] arguments)
        {
            try
            {
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                bool isNew;
                bool automatic = Array.IndexOf(arguments, "--autostart") >= 0;
                using (var mutex = new Mutex(true, "Local\\MusicBarTaskbarLyrics", out isNew))
                {
                    if (!isNew)
                    {
                        if (!automatic)
                        {
                            try { using (var signal = EventWaitHandle.OpenExisting("Local\\MusicBarOpenSettings")) signal.Set(); }
                            catch (WaitHandleCannotBeOpenedException) { MessageBox.Show("MusicBar 正在启动，请稍后再次打开，或使用已设置的快捷键。", "MusicBar", MessageBoxButtons.OK, MessageBoxIcon.Information); }
                        }
                        return;
                    }
                    // Create the activation event immediately after taking the mutex.  Previously it
                    // was created only after the controller, overlay and form were built.  A second
                    // launch during that window could not signal the first instance, making the user
                    // click the shortcut twice before settings appeared.
                    using (var openSettings = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\MusicBarOpenSettings"))
                    using (var uninstall = new EventWaitHandle(false, EventResetMode.ManualReset,
                        "Local\\MusicBarUninstall-" + GetCurrentProcessId().ToString(CultureInfo.InvariantCulture)))
                    {
                        var store = new SettingsStore(AppDomain.CurrentDomain.BaseDirectory);
                        DiagnosticsLog.Initialize(store.DataDirectory);
                        DiagnosticsLog.Write("启动", "MusicBar " + Application.ProductVersion + " 启动；诊断日志按日期保存在 data\\logs。");
                        var settings = store.Load();
                        Theme.SetAppearance(settings.UseDaylightAt(DateTime.Now), settings.InterfaceStyle == "glass");
                        using (var controller = new LyricController(settings, store))
                        using (var overlay = new LyricOverlay())
                        using (var form = new MainForm(controller, overlay, automatic))
                        {
                            form.Shown += delegate { controller.Start(); };
                            RegisteredWaitHandle activationRegistration = null, uninstallRegistration = null;
                            // Register after WinForms has created the form handle.  The event is
                            // kept signaled until then, so a launch during startup cannot be
                            // consumed by a callback that has nowhere to post its activation.
                            form.Load += delegate
                            {
                                activationRegistration = ThreadPool.RegisterWaitForSingleObject(openSettings, delegate
                                {
                                    try { if (!form.IsDisposed && form.IsHandleCreated) form.BeginInvoke((MethodInvoker)delegate { if (!form.IsDisposed) form.RestoreWindow(); }); }
                                    catch (InvalidOperationException) { }
                                }, null, Timeout.Infinite, false);
                                uninstallRegistration = ThreadPool.RegisterWaitForSingleObject(uninstall, delegate
                                {
                                    try { form.BeginInvoke((MethodInvoker)delegate { if (!form.IsDisposed) form.ExitApplication(); }); }
                                    catch (InvalidOperationException) { }
                                }, null, Timeout.Infinite, true);
                            };
                            try { Application.Run(form); }
                            finally
                            {
                                if (activationRegistration != null) activationRegistration.Unregister(null);
                                if (uninstallRegistration != null) uninstallRegistration.Unregister(null);
                                DiagnosticsLog.Write("退出", "MusicBar 正常关闭。");
                                DiagnosticsLog.Shutdown();
                            }
                        }
                    }
                    mutex.ReleaseMutex();
                }
            }
            catch (Exception ex)
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "startup-error.txt");
                try { File.WriteAllText(path, ex.ToString()); } catch { }
                DiagnosticsLog.Write("启动失败", ex.ToString());
                DiagnosticsLog.Shutdown();
                MessageBox.Show("启动失败：" + ex.Message + Environment.NewLine + "请检查 Windows 10 1809 / Windows 11 和 .NET Framework 4.8。", "MusicBar", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }
}
