// EmojiPicker by Rohan Kumar - puts an emoji into the app you are typing in (C# 5).
// Default: "type" it with SendInput + KEYEVENTF_UNICODE. The picker never took focus, so the app's caret
// and selection are untouched and your clipboard is never used.
// Compatibility mode: paste through the clipboard and put the old clipboard content back afterwards.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace EmojiPicker
{
    public static class Inserter
    {
        static DispatcherTimer restoreTimer;
        static DataObject savedClip;
        static bool haveSaved;

        public static void Insert(string emoji)
        {
            if (Store.InsertMode == 1) Paste(emoji); else TypeText(emoji);
        }

        static Native.INPUT Unit(ushort scan, uint flags)
        {
            Native.INPUT i = new Native.INPUT();
            i.type = Native.INPUT_KEYBOARD;
            i.u.ki.vk = 0;
            i.u.ki.scan = scan;
            i.u.ki.flags = flags;
            return i;
        }

        static Native.INPUT Vk(ushort vk, bool up)
        {
            Native.INPUT i = new Native.INPUT();
            i.type = Native.INPUT_KEYBOARD;
            i.u.ki.vk = vk;
            i.u.ki.flags = up ? Native.KEYEVENTF_KEYUP : 0;
            return i;
        }

        public static void TypeText(string s)
        {
            List<Native.INPUT> list = new List<Native.INPUT>();
            foreach (char ch in s)
            {
                list.Add(Unit(ch, Native.KEYEVENTF_UNICODE));
                list.Add(Unit(ch, Native.KEYEVENTF_UNICODE | Native.KEYEVENTF_KEYUP));
            }
            Native.INPUT[] arr = list.ToArray();
            uint sent = Native.SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(Native.INPUT)));
            if (sent != arr.Length) Store.Log("SendInput sent " + sent + " of " + arr.Length);
        }

        static void SnapshotClipboard()
        {
            if (haveSaved) return;        // a restore is still pending: keep the ORIGINAL content
            haveSaved = true; savedClip = null;
            try
            {
                IDataObject d = Clipboard.GetDataObject();
                if (d == null) return;
                DataObject copy = new DataObject();
                bool any = false;
                foreach (string fmt in d.GetFormats(false))
                {
                    try
                    {
                        object o = d.GetData(fmt, false);
                        if (o != null) { copy.SetData(fmt, o); any = true; }
                    }
                    catch { }
                }
                if (any) savedClip = copy;
            }
            catch { }
        }

        static void RestoreClipboard()
        {
            if (restoreTimer != null) restoreTimer.Stop();
            try
            {
                if (savedClip != null) Clipboard.SetDataObject(savedClip, true);
            }
            catch { }
            savedClip = null; haveSaved = false;
        }

        public static void Paste(string s)
        {
            SnapshotClipboard();
            bool ok = false;
            for (int i = 0; i < 8 && !ok; i++)
            {
                try { Clipboard.SetText(s); ok = true; }
                catch { System.Threading.Thread.Sleep(15); }
            }
            if (!ok) { Store.Log("clipboard busy, paste skipped"); RestoreClipboard(); return; }
            Native.INPUT[] arr = new Native.INPUT[] { Vk(0x11, false), Vk(0x56, false), Vk(0x56, true), Vk(0x11, true) };
            Native.SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(Native.INPUT)));
            if (restoreTimer == null)
            {
                restoreTimer = new DispatcherTimer();
                restoreTimer.Interval = TimeSpan.FromMilliseconds(500);
                restoreTimer.Tick += delegate { RestoreClipboard(); };
            }
            restoreTimer.Stop(); restoreTimer.Start();
        }
    }
}
