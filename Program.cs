// EmojiPicker by Rohan Kumar - entry point, tray icon, auto-update scheduling (C# 5).
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace EmojiPicker
{
    public class App : Application
    {
        const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string StartupName = "EmojiPicker";

        InputHook hook;
        PickerWindow picker;
        Forms.NotifyIcon tray;
        Forms.ToolStripMenuItem infoItem, artItem, typeItem, pasteItem, startupItem;
        DispatcherTimer updateTimer;
        Icon trayIcon;
        EventWaitHandle showEvent;

        [STAThread]
        public static void Main(string[] args)
        {
            string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            bool created;
            Mutex mutex = new Mutex(true, "RohanEmojiPicker_SingleInstance", out created);
            if (!created)
            {
                // already running: just ask the running instance to open the picker
                string ev = cmd == "/exit" ? "Exit" : cmd == "/tray" ? "TrayOn" : cmd == "/hidetray" ? "TrayOff" : "Show";
                try { EventWaitHandle.OpenExisting("RohanEmojiPicker_" + ev).Set(); } catch { }
                return;
            }
            if (cmd == "/exit") return;     // nothing running
            App app = new App();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.Startup += delegate { try { app.Init(); } catch (Exception ex) { Store.Log("startup failed: " + ex); throw; } };
            app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
            {
                Store.Log("unhandled: " + e.Exception);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Store.Log("fatal: " + e.ExceptionObject);
            };
            app.Run();
            GC.KeepAlive(mutex);
        }

        void Init()
        {
            Store.Post = delegate(Action a) { Dispatcher.BeginInvoke(a); };
            Store.Load();

            hook = new InputHook();
            picker = new PickerWindow(hook);
            hook.Toggle += delegate { picker.Toggle(); };
            hook.Start();
            // after sleep / lock screen Windows can drop low-level hooks: put ours back
            try
            {
                Microsoft.Win32.SystemEvents.PowerModeChanged += delegate(object s, Microsoft.Win32.PowerModeChangedEventArgs e)
                { if (e.Mode == Microsoft.Win32.PowerModes.Resume) hook.Reinstall(); };
                Microsoft.Win32.SystemEvents.SessionSwitch += delegate(object s, Microsoft.Win32.SessionSwitchEventArgs e)
                { if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock) hook.Reinstall(); };
            }
            catch { }

            BuildTray();
            if (!hook.KeyboardHookOk) Store.Log("could not install the keyboard hook");

            // a second launch (or the .bat helpers) talks to this instance through named events
            string[] names = new string[] { "Show", "Exit", "TrayOn", "TrayOff" };
            EventWaitHandle[] evs = new EventWaitHandle[4];
            for (int i = 0; i < 4; i++) evs[i] = new EventWaitHandle(false, EventResetMode.AutoReset, "RohanEmojiPicker_" + names[i]);
            Thread w = new Thread(delegate()
            {
                while (true)
                {
                    int k = WaitHandle.WaitAny(evs);
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (k == 0) picker.ShowPicker();
                        else if (k == 1) Quit();
                        else SetTrayVisible(k == 2);
                    }));
                }
            });
            w.IsBackground = true; w.Start();

            if (Store.AutoStart) SetStartup(true);   // always come back after a restart so the Windows panel never opens

            picker.Prewarm();
            Store.Log("started; keyboard hook " + (hook.KeyboardHookOk ? "ok" : "FAILED") + "; startup entry " + (IsStartup() ? "on" : "off"));

            // Windows (ctfmon / TextInputHost) can install its own keyboard hook AFTER ours, which puts it in front of
            // us in the chain so it sees Win+. first. Putting our hook back in front is cheap and harmless.
            DispatcherTimer hookTimer = new DispatcherTimer();
            int ticks = 0;
            hookTimer.Interval = TimeSpan.FromSeconds(15);
            hookTimer.Tick += delegate
            {
                ticks++;
                hook.Reinstall();
                if (ticks == 2) hookTimer.Interval = TimeSpan.FromSeconds(90);
            };
            hookTimer.Start();

            // first check ~20 s after start, then re-check every 6 h (a real download happens at most weekly)
            DispatcherTimer first = new DispatcherTimer();
            first.Interval = TimeSpan.FromSeconds(20);
            first.Tick += delegate { first.Stop(); BackgroundUpdate(); };
            first.Start();
            updateTimer = new DispatcherTimer();
            updateTimer.Interval = TimeSpan.FromHours(6);
            updateTimer.Tick += delegate { BackgroundUpdate(); };
            updateTimer.Start();
        }

        void Balloon(int ms, string title, string text, Forms.ToolTipIcon icon)
        {
            if (tray != null && tray.Visible) tray.ShowBalloonTip(ms, title, text, icon);
        }

        void SetTrayVisible(bool on)
        {
            Store.ShowTray = on; Store.SaveSettings();
            tray.Visible = on;
        }

        void BackgroundUpdate()
        {
            Store.CheckForUpdate(false, delegate(UpdateResult r)
            {
                if (r.Ok && !r.Skipped && r.Added > 0)
                    Balloon(4000, "Emoji Picker", r.Message, Forms.ToolTipIcon.Info);
                if (r.Ok) FetchArt();
            });
        }

        void FetchArt()
        {
            Store.FetchMissingArt(delegate { picker.DataChanged(); });
        }

        void CheckNow()
        {
            Balloon(2000, "Emoji Picker", "Checking for new emojis...", Forms.ToolTipIcon.None);
            Store.CheckForUpdate(true, delegate(UpdateResult r)
            {
                Balloon(4000, "Emoji Picker", r.Message ?? "Done", r.Ok ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning);
                if (r.Ok) { picker.DataChanged(); FetchArt(); }
            });
        }

        void BuildTray()
        {
            byte[] png = Art.ReadResource("icon.png");
            if (png != null)
            {
                using (Bitmap src = new Bitmap(new MemoryStream(png)))
                using (Bitmap bmp = new Bitmap(32, 32))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.DrawImage(src, 0, 0, 32, 32);
                    }
                    IntPtr h = bmp.GetHicon();
                    trayIcon = (Icon)Icon.FromHandle(h).Clone();
                    Native.DestroyIcon(h);
                }
            }
            tray = new Forms.NotifyIcon();
            tray.Icon = trayIcon ?? SystemIcons.Application;
            tray.Text = "Emoji Picker  (Win + .)";
            tray.Visible = Store.ShowTray;

            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open picker   (Win + .)", null, delegate { picker.ShowPicker(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Check for new emojis now", null, delegate { CheckNow(); });
            infoItem = new Forms.ToolStripMenuItem(); infoItem.Enabled = false;
            menu.Items.Add(infoItem);
            artItem = new Forms.ToolStripMenuItem("Download artwork for brand-new emojis");
            artItem.Click += delegate { Store.FetchArt = !Store.FetchArt; Store.SaveSettings(); if (Store.FetchArt) FetchArt(); };
            menu.Items.Add(artItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            Forms.ToolStripMenuItem ins = new Forms.ToolStripMenuItem("Insert method");
            typeItem = new Forms.ToolStripMenuItem("Type directly (keeps your clipboard)");
            pasteItem = new Forms.ToolStripMenuItem("Paste via clipboard (compatibility)");
            typeItem.Click += delegate { Store.InsertMode = 0; Store.SaveSettings(); };
            pasteItem.Click += delegate { Store.InsertMode = 1; Store.SaveSettings(); };
            ins.DropDownItems.Add(typeItem); ins.DropDownItems.Add(pasteItem);
            menu.Items.Add(ins);
            startupItem = new Forms.ToolStripMenuItem("Start with Windows");
            startupItem.Click += delegate { bool on = !IsStartup(); Store.AutoStart = on; Store.SaveSettings(); SetStartup(on); };
            menu.Items.Add(startupItem);
            menu.Items.Add("Hide this tray icon (run silently)", null, delegate { SetTrayVisible(false); });
            menu.Items.Add("Open data folder", null, delegate
            {
                try { Process.Start("explorer.exe", "\"" + Store.Dir + "\""); } catch { }
            });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Quit(); });
            menu.Opening += delegate
            {
                infoItem.Text = "Emoji data: " + Store.All.Count + " emojis (" + Store.DataStamp + ")";
                artItem.Checked = Store.FetchArt;
                typeItem.Checked = Store.InsertMode == 0;
                pasteItem.Checked = Store.InsertMode == 1;
                startupItem.Checked = IsStartup();
            };
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object s, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left) picker.ShowPicker();
            };
        }

        static bool IsStartup()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StartupKey))
                    return k != null && k.GetValue(StartupName) != null;
            }
            catch { return false; }
        }

        static void SetStartup(bool on)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StartupKey, true))
                {
                    if (on) k.SetValue(StartupName, "\"" + Process.GetCurrentProcess().MainModule.FileName + "\"");
                    else k.DeleteValue(StartupName, false);
                }
                if (on)
                {
                    // If it was ever switched off in Task Manager > Startup apps, Windows ignores the Run entry. Switch it back on.
                    using (Microsoft.Win32.RegistryKey a = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"))
                    {
                        a.SetValue(StartupName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, Microsoft.Win32.RegistryValueKind.Binary);
                    }
                }
            }
            catch { }
        }

        // Tray "Exit" ends the whole process - nothing stays running.
        void Quit()
        {
            try { hook.Stop(); } catch { }
            try { tray.Visible = false; tray.Dispose(); } catch { }
            Environment.Exit(0);
        }
    }
}
