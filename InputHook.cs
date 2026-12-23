// EmojiPicker by Rohan Kumar - global input handling (C# 5).
//
//  * Keyboard hook (always on): swallows Win+. / Win+; before Windows opens its own panel.
//    This part is the already-tested logic from the previous versions, unchanged.
//  * While the picker is open the hook also routes typing/arrows/Enter/Esc/Tab to the picker.
//    The picker window itself never takes focus, so the app you are typing in keeps its caret
//    and selection, exactly like the Windows panel.
//  * Mouse hook + foreground watcher exist only while the picker is open (zero cost otherwise).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Threading;

namespace EmojiPicker
{
    public enum Cmd
    {
        None, Left, Right, Up, Down, PageUp, PageDown, Home, End, Enter, ShiftEnter, Escape,
        NextCat, PrevCat, Backspace, ClearAll, ToneNext, TonePrev, Category, Char
    }

    public class KeyCmd
    {
        public Cmd Cmd;
        public char Ch;
        public int N;
        public KeyCmd(Cmd c) { Cmd = c; }
    }

    public class InputHook
    {
        IntPtr kb = IntPtr.Zero, ms = IntPtr.Zero, fg = IntPtr.Zero;
        Native.HookProc kbProc, msProc;      // keep delegates alive
        Native.WinEventProc fgProc;
        Dispatcher disp;

        public event Action Toggle;                  // Win + . pressed
        public event Action<KeyCmd> Key;             // key for the open picker
        public event Action OutsideClick;            // mouse pressed outside the picker
        public event Action<int> Wheel;              // wheel over the picker (+up / -down)
        public event Action<IntPtr> ForegroundChanged;

        public Func<bool> SearchEmpty;               // picker: nothing typed in search and no menu open
        public bool Capture;                         // true while the picker is visible
        public Native.RECT Rect;                     // picker rectangle in screen pixels

        // --- Win+. state machine (unchanged from the tested version) ---
        bool swallowUpPeriod, swallowUpSemi;
        bool periodDown, semiDown;   // physical state: kills auto-repeat toggles
        bool winDown;                // tracked from the hook itself
        bool swallowWinUp;           // dot-first order: Win down was swallowed
        // --- picker key capture ---
        HashSet<uint> swallowed = new HashSet<uint>();

        // The keyboard hook lives on its OWN thread with its own message loop and high priority.
        // Windows silently lets a key through when a low-level hook answers too slowly (~300 ms);
        // with the hook on the UI thread, a busy UI (start-up, rendering, GC, disk) could make
        // Win+. slip through to the Windows panel. Here the hook never waits for the UI.
        Thread hookThread;
        uint hookThreadId;
        readonly ManualResetEvent hookReady = new ManualResetEvent(false);

        public void Start()
        {
            disp = Dispatcher.CurrentDispatcher;
            kbProc = KeyProc; msProc = MouseProc; fgProc = FgProc;
            hookThread = new Thread(HookLoop);
            hookThread.Name = "EmojiPickerKeyHook";
            hookThread.IsBackground = true;
            hookThread.Priority = ThreadPriority.Highest;
            hookThread.Start();
            hookReady.WaitOne(3000);
        }

        void InstallKb()
        {
            if (kb != IntPtr.Zero) { Native.UnhookWindowsHookEx(kb); kb = IntPtr.Zero; }
            kb = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, kbProc, Native.GetModuleHandle(null), 0);
            winDown = false; periodDown = false; semiDown = false;
            swallowUpPeriod = false; swallowUpSemi = false; swallowWinUp = false;
        }

        void HookLoop()
        {
            hookThreadId = Native.GetCurrentThreadId();
            InstallKb();
            hookReady.Set();
            Native.MSG m;
            while (Native.GetMessage(out m, IntPtr.Zero, 0, 0) > 0)
            {
                if (m.message == Native.WM_APP)   // re-install request (puts our hook first in the chain again)
                {
                    if (!winDown && !periodDown && !semiDown && !swallowWinUp) InstallKb();   // never in the middle of a key combo
                    continue;
                }
                Native.TranslateMessage(ref m);
                Native.DispatchMessage(ref m);
            }
            if (kb != IntPtr.Zero) { Native.UnhookWindowsHookEx(kb); kb = IntPtr.Zero; }
        }

        // Re-install the keyboard hook (after resume from sleep / unlock, in case Windows dropped it).
        public void Reinstall()
        {
            if (hookThreadId != 0) Native.PostThreadMessage(hookThreadId, Native.WM_APP, IntPtr.Zero, IntPtr.Zero);
        }

        public bool KeyboardHookOk { get { return kb != IntPtr.Zero; } }

        public void Stop()
        {
            SetCapture(false);
            if (hookThreadId != 0) Native.PostThreadMessage(hookThreadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (hookThread != null) hookThread.Join(500);
        }

        // Turn picker routing on/off. The mouse hook and the foreground watcher live only while on.
        public void SetCapture(bool on)
        {
            Capture = on;
            if (on)
            {
                if (ms == IntPtr.Zero)
                    ms = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, msProc, Native.GetModuleHandle(null), 0);
                if (fg == IntPtr.Zero)
                    fg = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
                        IntPtr.Zero, fgProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
            }
            else
            {
                if (ms != IntPtr.Zero) { Native.UnhookWindowsHookEx(ms); ms = IntPtr.Zero; }
                if (fg != IntPtr.Zero) { Native.UnhookWinEvent(fg); fg = IntPtr.Zero; }
            }
        }

        static bool WinDownAsync()
        {
            return Native.IsDown(0x5B) || Native.IsDown(0x5C);
        }

        // Inject an unassigned dummy key (vkE8) while Win is held, so Windows
        // sees "Win + something" and does NOT open Start on Win release.
        static void InjectDummy()
        {
            Native.keybd_event(0xE8, 0, 0, IntPtr.Zero);
            Native.keybd_event(0xE8, 0, 0x0002 /*KEYEVENTF_KEYUP*/, IntPtr.Zero);
        }

        int lastLatency;
        void FireToggle()
        {
            // diagnostics: how late did Windows deliver this key to the hook (ms)? large = busy system
            Store.Log("Win+. received by the hook (key delivered " + lastLatency + " ms late)");
            Action a = Toggle;
            if (a != null) disp.BeginInvoke(a);
        }

        void PostKey(KeyCmd c)
        {
            Action<KeyCmd> h = Key;
            if (h != null) disp.BeginInvoke(new Action(delegate { h(c); }));
        }

        IntPtr Next(int code, IntPtr w, IntPtr l) { return Native.CallNextHookEx(kb, code, w, l); }

        IntPtr KeyProc(int code, IntPtr w, IntPtr l)
        {
            if (code < 0) return Next(code, w, l);
            Native.KBDLLHOOKSTRUCT k =
                (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(l, typeof(Native.KBDLLHOOKSTRUCT));
            if ((k.flags & 0x10) != 0) // LLKHF_INJECTED: our dummy / SendInput
                return Next(code, w, l);
            int msg = w.ToInt32();
            bool down = msg == 0x0100 || msg == 0x0104; // WM_KEYDOWN / WM_SYSKEYDOWN
            bool up = msg == 0x0101 || msg == 0x0105;
            uint vk = k.vkCode;
            lastLatency = unchecked((int)((uint)Environment.TickCount - k.time));

            if (vk == 0x5B || vk == 0x5C) // VK_LWIN / VK_RWIN
            {
                if (down)
                {
                    bool first = !winDown;
                    winDown = true;
                    if (swallowWinUp) return (IntPtr)1; // repeats of swallowed Win
                    if (first && (periodDown || semiDown))
                    {
                        // Dot held first, then Win: swallow Win entirely so
                        // Start never sees it, and toggle the picker.
                        swallowWinUp = true;
                        if (periodDown) swallowUpPeriod = true;
                        if (semiDown) swallowUpSemi = true;
                        FireToggle();
                        return (IntPtr)1;
                    }
                }
                else if (up)
                {
                    winDown = false;
                    if (swallowWinUp) { swallowWinUp = false; return (IntPtr)1; }
                }
                return Next(code, w, l);
            }

            if (vk == 0xBE /*VK_OEM_PERIOD*/ || vk == 0xBA /*VK_OEM_1 ;*/)
            {
                bool period = vk == 0xBE;
                if (down)
                {
                    bool repeat = period ? periodDown : semiDown;
                    if (period) periodDown = true; else semiDown = true;
                    if (winDown || WinDownAsync())
                    {
                        if (!repeat)
                        {
                            if (period) swallowUpPeriod = true; else swallowUpSemi = true;
                            InjectDummy(); // stop Start opening on Win release
                            FireToggle();
                        }
                        return (IntPtr)1; // swallow down + auto-repeats
                    }
                }
                else if (up)
                {
                    if (period) periodDown = false; else semiDown = false;
                    if ((period && swallowUpPeriod) || (!period && swallowUpSemi))
                    {
                        if (period) swallowUpPeriod = false; else swallowUpSemi = false;
                        return (IntPtr)1;
                    }
                }
                // not a Win combo: '.' and ';' are ordinary characters for the search box below
            }

            // ---- picker routing ----
            if (up)
            {
                if (swallowed.Remove(vk)) return (IntPtr)1;   // matching key-up of a key we consumed
                return Next(code, w, l);
            }
            if (down && Capture)
            {
                bool repeat = swallowed.Contains(vk);
                KeyCmd c = Translate(k, repeat);
                if (c != null)
                {
                    swallowed.Add(vk);
                    if (c.Cmd != Cmd.None) PostKey(c);
                    return (IntPtr)1;
                }
            }
            return Next(code, w, l);
        }

        // Decide whether this key belongs to the picker. null = let it through to the app.
        KeyCmd Translate(Native.KBDLLHOOKSTRUCT k, bool repeat)
        {
            uint vk = k.vkCode;
            bool shift = Native.IsDown(0x10), ctrl = Native.IsDown(0x11), alt = Native.IsDown(0x12);
            bool altGr = ctrl && alt && Native.IsDown(0xA5) && !Native.IsDown(0xA3);
            if (winDown || WinDownAsync()) return null;       // Win+anything stays with Windows
            if (altGr) { ctrl = false; alt = false; }          // AltGr is just a way to type characters

            switch (vk)
            {
                case 0x1B: // Esc
                    if (ctrl || alt) return null;
                    return new KeyCmd(Cmd.Escape);
                case 0x0D: // Enter / numpad Enter
                    if (ctrl || alt) return null;
                    if (repeat) return new KeyCmd(Cmd.None);   // holding Enter inserts once
                    return new KeyCmd(shift ? Cmd.ShiftEnter : Cmd.Enter);
                case 0x25: case 0x27: case 0x26: case 0x28: // arrows
                    if (alt) return null;
                    if (ctrl)
                    {
                        if (vk == 0x26) return new KeyCmd(Cmd.TonePrev);
                        if (vk == 0x28) return new KeyCmd(Cmd.ToneNext);
                        return null;
                    }
                    return new KeyCmd(vk == 0x25 ? Cmd.Left : vk == 0x27 ? Cmd.Right : vk == 0x26 ? Cmd.Up : Cmd.Down);
                case 0x21: case 0x22: case 0x24: case 0x23: // PgUp PgDn Home End
                    if (ctrl || alt) return null;
                    return new KeyCmd(vk == 0x21 ? Cmd.PageUp : vk == 0x22 ? Cmd.PageDown : vk == 0x24 ? Cmd.Home : Cmd.End);
                case 0x09: // Tab
                    if (ctrl || alt) return null;               // Alt+Tab / Ctrl+Tab stay with Windows / the app
                    return new KeyCmd(shift ? Cmd.PrevCat : Cmd.NextCat);
                case 0x08: // Backspace
                    if (alt) return null;
                    if (!ctrl && SearchEmpty != null && SearchEmpty())
                    {
                        // nothing to erase in the search box: you are fixing the text, so close the
                        // picker and let this Backspace go to the app
                        PostKey(new KeyCmd(Cmd.Escape));
                        return null;
                    }
                    return new KeyCmd(ctrl ? Cmd.ClearAll : Cmd.Backspace);
                case 0x2E: // Delete
                    if (ctrl || alt) return null;
                    return new KeyCmd(Cmd.ClearAll);
            }

            if (ctrl && !alt && !shift && vk >= 0x30 && vk <= 0x39)   // Ctrl+1 .. Ctrl+0
            {
                KeyCmd cat = new KeyCmd(Cmd.Category);
                cat.N = vk == 0x30 ? 9 : (int)vk - 0x31;
                return cat;
            }
            if (ctrl || alt) return null;                      // every other Ctrl/Alt shortcut belongs to the app

            // printable character, translated with the layout of the app you are typing in
            byte[] state = new byte[256];
            if (shift) state[0x10] = 0x80;
            if ((Native.GetKeyState(0x14) & 1) != 0) state[0x14] = 1;
            if (altGr) { state[0x11] = 0x80; state[0x12] = 0x80; }
            uint pid;
            IntPtr fgw = Native.GetForegroundWindow();
            uint tid = fgw == IntPtr.Zero ? 0 : Native.GetWindowThreadProcessId(fgw, out pid);
            IntPtr hkl = Native.GetKeyboardLayout(tid);
            StringBuilder sb = new StringBuilder(8);
            int r = Native.ToUnicodeEx(vk, k.scanCode, state, sb, sb.Capacity, 4 /*don't alter dead-key state*/, hkl);
            if (r == 1 && sb[0] >= ' ' && sb[0] != (char)0x7F)
            {
                KeyCmd ch = new KeyCmd(Cmd.Char);
                ch.Ch = sb[0];
                return ch;
            }
            return null;
        }

        bool Inside(Native.POINT p)
        {
            return p.X >= Rect.Left && p.X < Rect.Right && p.Y >= Rect.Top && p.Y < Rect.Bottom;
        }

        IntPtr MouseProc(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0 && Capture)
            {
                Native.MSLLHOOKSTRUCT m = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(l, typeof(Native.MSLLHOOKSTRUCT));
                if ((m.flags & 1) == 0) // not injected
                {
                    int msg = w.ToInt32();
                    if (msg == 0x0201 || msg == 0x0204 || msg == 0x0207 || msg == 0x020B) // L/R/M/X button down
                    {
                        if (!Inside(m.pt))
                        {
                            Action a = OutsideClick;
                            if (a != null) disp.BeginInvoke(a);
                        }
                    }
                    else if (msg == 0x020A) // wheel
                    {
                        if (Inside(m.pt))
                        {
                            int delta = (short)((m.mouseData >> 16) & 0xFFFF);
                            Action<int> h = Wheel;
                            if (h != null) disp.BeginInvoke(new Action(delegate { h(delta); }));
                            return (IntPtr)1;   // we scroll the picker ourselves; never scroll the app behind it
                        }
                    }
                }
            }
            return Native.CallNextHookEx(ms, code, w, l);
        }

        void FgProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            Action<IntPtr> h = ForegroundChanged;
            if (h != null) h(hwnd);
        }
    }

    // Last line of defence: if Windows' own emoji panel still opens (host process TextInputHost),
    // hide it again. Only ever runs for ~1.5 s right after a Win+. press, so nothing else is touched.
    public static class PanelGuard
    {
        public static int LastActive;   // Environment.TickCount of the last time the panel was closed
        static readonly string[] hostNames = { "textinputhost" };

        static bool IsPanelHost(uint pid)
        {
            try
            {
                string n = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant();
                foreach (string h in hostNames) if (n == h) return true;
            }
            catch { }
            return false;
        }

        // returns true if a visible Windows panel window was found and closed
        public static bool CloseWindowsPanel()
        {
            bool closed = false;
            Native.EnumWindows(delegate(IntPtr hwnd, IntPtr lp)
            {
                try
                {
                    if (!Native.IsWindowVisible(hwnd)) return true;
                    uint pid;
                    Native.GetWindowThreadProcessId(hwnd, out pid);
                    if (pid == 0 || !IsPanelHost(pid)) return true;
                    Native.RECT r;
                    if (!Native.GetWindowRect(hwnd, out r)) return true;
                    if (r.Right - r.Left < 120 || r.Bottom - r.Top < 120) return true;   // ignore tiny helper windows
                    Native.PostMessage(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    Native.ShowWindow(hwnd, 0 /*SW_HIDE*/);
                    closed = true;
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            if (closed) { LastActive = Environment.TickCount; Store.Log("Windows emoji panel appeared and was closed"); }
            return closed;
        }
    }
}
