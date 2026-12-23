// EmojiPicker by Rohan Kumar - artwork loading (C# 5).
// Microsoft Fluent emoji images live in art.pak as small atlas pages (one per category / skin tone).
// A page is decoded only when something on it is drawn, and everything is released again
// shortly after the picker closes, so idle memory stays low.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EmojiPicker
{
    public static class Art
    {
        public const int Cell = 48;
        class PageInfo { public long Off; public int Len, W, H; }
        static Dictionary<int, PageInfo> index;
        static Stream pak;
        static long dataStart;
        static readonly Dictionary<int, BitmapSource> pages = new Dictionary<int, BitmapSource>();
        static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>();
        static readonly Dictionary<string, ImageSource> icons = new Dictionary<string, ImageSource>();

        public static byte[] ReadResource(string suffix)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            foreach (string name in asm.GetManifestResourceNames())
                if (name.EndsWith(suffix))
                    using (Stream s = asm.GetManifestResourceStream(name))
                    {
                        byte[] b = new byte[s.Length];
                        int n = 0;
                        while (n < b.Length) { int r = s.Read(b, n, b.Length - n); if (r <= 0) break; n += r; }
                        return b;
                    }
            return null;
        }

        static void Init()
        {
            if (index != null) return;
            index = new Dictionary<int, PageInfo>();
            Assembly asm = Assembly.GetExecutingAssembly();
            foreach (string name in asm.GetManifestResourceNames())
                if (name.EndsWith("art.pak")) { pak = asm.GetManifestResourceStream(name); break; }
            if (pak == null) return;
            BinaryReader br = new BinaryReader(pak);
            pak.Position = 0;
            br.ReadBytes(4);
            int count = br.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                int id = br.ReadInt32();
                PageInfo p = new PageInfo();
                p.Off = br.ReadInt32(); p.Len = br.ReadInt32(); p.W = br.ReadInt32(); p.H = br.ReadInt32();
                index[id] = p;
            }
            dataStart = 8 + count * 20;
        }

        static BitmapSource LoadPage(int id)
        {
            BitmapSource bs;
            if (pages.TryGetValue(id, out bs)) return bs;
            Init();
            PageInfo p;
            if (pak == null || !index.TryGetValue(id, out p)) return null;
            byte[] buf = new byte[p.Len];
            pak.Position = dataStart + p.Off;
            int n = 0;
            while (n < buf.Length) { int r = pak.Read(buf, n, buf.Length - n); if (r <= 0) break; n += r; }
            BitmapImage bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.StreamSource = new MemoryStream(buf);
            bi.EndInit();
            bi.Freeze();
            pages[id] = bi;
            return bi;
        }

        static ImageSource LoadDisk(string key)
        {
            try
            {
                byte[] b = File.ReadAllBytes(Path.Combine(ArtIndex.DiskDir, key + ".png"));
                BitmapImage bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 72;
                bi.StreamSource = new MemoryStream(b);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        // Image for drawing in the grid (shares the decoded page; released by Trim).
        public static ImageSource Get(string emoji)
        {
            string key = ArtIndex.Key(emoji);
            ImageSource img;
            if (cache.TryGetValue(key, out img)) return img;
            int[] loc;
            if (ArtIndex.Map.TryGetValue(key, out loc))
            {
                BitmapSource page = LoadPage(loc[0]);
                if (page != null)
                {
                    CroppedBitmap cb = new CroppedBitmap(page, new Int32Rect(loc[1] * Cell, loc[2] * Cell, Cell, Cell));
                    cb.Freeze();
                    img = cb;
                }
            }
            else if (ArtIndex.Disk.Contains(key)) img = LoadDisk(key);
            cache[key] = img;
            return img;
        }

        // Small independent copy (does not keep a whole page alive) for permanent UI icons.
        public static ImageSource Icon(string emoji)
        {
            ImageSource img;
            if (icons.TryGetValue(emoji, out img)) return img;
            ImageSource src = Get(emoji);
            BitmapSource bs = src as BitmapSource;
            if (bs != null)
            {
                int w = bs.PixelWidth, h = bs.PixelHeight;
                byte[] px = new byte[w * h * 4];
                int stride = w * 4;
                bs.CopyPixels(px, stride, 0);
                BitmapSource copy = BitmapSource.Create(w, h, 96, 96, bs.Format, null, px, stride);
                copy.Freeze();
                img = copy;
            }
            icons[emoji] = img;
            return img;
        }

        // Drop decoded pages and cached crops (called some seconds after the picker closes).
        public static void Trim()
        {
            pages.Clear();
            cache.Clear();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            try { Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), (IntPtr)(-1), (IntPtr)(-1)); } catch { }
        }
    }
}
