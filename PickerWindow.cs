// EmojiPicker by Rohan Kumar - the picker window (C# 5).
// The window is NON-ACTIVATING: it never takes keyboard focus away from the app you are typing in
// (like the Windows panel). Keyboard input arrives through InputHook; clicks are handled normally
// but never activate the window, never close it and never reach the app behind it.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace EmojiPicker
{
    public class PickerWindow : Window
    {
        static readonly string[] CatNames = { "Recent", "Smileys & emotion", "People & body", "Animals & nature",
            "Food & drink", "Travel & places", "Activities", "Objects", "Symbols", "Flags" };
        static readonly string[] CatIcons = { "\U0001F558", "\U0001F600", "\U0001F44B", "\U0001F436", "\U0001F354",
            "\u2708\uFE0F", "\u26BD", "\U0001F4A1", "\u2764\uFE0F", "\U0001F3F3\uFE0F" };
        static readonly int[] CatGroup = { -1, 0, 1, 3, 4, 5, 6, 7, 8, 9 };   // tab index -> emojibase group
        static readonly string[] ToneLabels = { "Default skin tone", "Light skin tone", "Medium-light skin tone",
            "Medium skin tone", "Medium-dark skin tone", "Dark skin tone" };

        // palette: neutral dark, semi-transparent, Windows blue accent
        static readonly Color AccentColor = Color.FromRgb(96, 205, 255);
        static readonly Brush Accent = Fz(new SolidColorBrush(AccentColor));
        static readonly Brush ChromeBg = Fz(new SolidColorBrush(Color.FromArgb(240, 32, 32, 32)));
        static readonly Brush ChromeBorder = Fz(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)));
        static readonly Brush FieldBg = Fz(new SolidColorBrush(Color.FromArgb(255, 45, 45, 45)));
        static readonly Brush FieldBorder = Fz(new SolidColorBrush(Color.FromArgb(255, 72, 72, 72)));
        static readonly Brush Fg = Fz(new SolidColorBrush(Color.FromRgb(242, 242, 242)));
        static readonly Brush Dim = Fz(new SolidColorBrush(Color.FromRgb(150, 150, 150)));
        static readonly Brush TabSel = Fz(new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)));
        static readonly Brush Clear = Brushes.Transparent;
        static readonly Brush PopBg = Fz(new SolidColorBrush(Color.FromArgb(255, 48, 48, 48)));
        static readonly Brush GlassField = Fz(new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)));
        static Brush Fz(Brush b) { b.Freeze(); return b; }

        readonly InputHook hook;
        EmojiGrid grid;
        Border chrome, bar, info, glassBox, glassThumb, grip;
        DockPanel dock;
        bool moving, resizing, glassDrag;
        System.Drawing.Point dragStart; double startLeft, startTop, startW, startH;
        Grid host;
        TextBlock searchText, placeholder, infoName, infoHint;
        Border caret, clearBtn, toneBtn, overlay;
        Image toneImg, infoImg;
        StackPanel overlayRow;
        const int TabCount = 10;
        Border[] tabs = new Border[TabCount];
        DispatcherTimer caretTimer, idleTimer, flashTimer;
        string search = "";
        int cat = 1;
        IntPtr hwnd, target;
        double scale = 1.0;
        int shownTick, lastActivity;
        bool prewarming;
        // overlay (skin tone menus)
        bool overlayOpen; int overlayIndex; List<Entry> overlayEntries; Action<Entry> overlayPick; List<Border> overlayCells;

        public PickerWindow(InputHook h)
        {
            hook = h;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = Store.WinW; Height = Store.WinH;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            FontFamily = new FontFamily("Segoe UI");
            BuildUi();
            ApplyGlass();
            SizeChanged += delegate { ResizeTabs(); };

            SourceInitialized += delegate { InitHandle(); };
            new WindowInteropHelper(this).EnsureHandle();
            InitHandle();   // no-op if SourceInitialized already ran

            hook.Key += OnKey;
            hook.SearchEmpty = delegate { return search.Length == 0 && !overlayOpen; };
            hook.OutsideClick += delegate { if (IsVisible && !prewarming) HidePicker(); };
            hook.Wheel += delegate(int d) { if (IsVisible && !overlayOpen) grid.WheelNotches(d); };
            hook.ForegroundChanged += OnForeground;

            caretTimer = new DispatcherTimer();
            caretTimer.Interval = TimeSpan.FromMilliseconds(530);
            caretTimer.Tick += delegate
            {
                caret.Visibility = caret.Visibility == Visibility.Visible ? Visibility.Hidden : Visibility.Visible;
                // safety net: an abandoned picker must not keep swallowing keystrokes forever
                if (IsVisible && Environment.TickCount - lastActivity > 180000) HidePicker();
            };
            idleTimer = new DispatcherTimer();
            idleTimer.Interval = TimeSpan.FromSeconds(12);
            idleTimer.Tick += delegate { idleTimer.Stop(); if (!IsVisible) ReleaseMemory(); };
            flashTimer = new DispatcherTimer();
            flashTimer.Interval = TimeSpan.FromMilliseconds(800);
            flashTimer.Tick += delegate { flashTimer.Stop(); UpdateInfo(); };
        }

        static readonly uint ownPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        bool handleReady;
        void InitHandle()
        {
            if (handleReady) return;
            hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            handleReady = true;
            int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            HwndSource src = HwndSource.FromHwnd(hwnd);
            if (src != null)
            {
                src.AddHook(WndProc);
                scale = src.CompositionTarget.TransformToDevice.M11;
            }
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0021) // WM_MOUSEACTIVATE: clicking the picker must never take focus
            {
                handled = true;
                return (IntPtr)3; // MA_NOACTIVATE
            }
            return IntPtr.Zero;
        }

        // ================= UI =================
        static TextBlock Text(string s, double size, Brush b)
        {
            TextBlock t = new TextBlock();
            t.Text = s; t.FontSize = size; t.Foreground = b;
            t.VerticalAlignment = VerticalAlignment.Center;
            return t;
        }

        static Image Pic(double size)
        {
            Image i = new Image();
            i.Width = size; i.Height = size; i.Stretch = Stretch.Uniform;
            RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
            return i;
        }

        void BuildUi()
        {
            host = new Grid();
            chrome = new Border();
            chrome.Background = ChromeBg; chrome.BorderBrush = ChromeBorder;
            chrome.BorderThickness = new Thickness(1); chrome.CornerRadius = new CornerRadius(12);
            chrome.Child = host;
            Content = chrome;

            dock = new DockPanel();
            dock.Margin = new Thickness(12, 12, 12, 10);
            host.Children.Add(dock);

            // ---- search bar ----
            bar = new Border();
            bar.Height = 38; bar.Margin = new Thickness(0, 0, 0, 6);
            bar.Background = GlassField; bar.BorderBrush = FieldBorder; bar.BorderThickness = new Thickness(1);
            bar.CornerRadius = new CornerRadius(8);
            DockPanel.SetDock(bar, Dock.Top);
            DockPanel sdock = new DockPanel();
            bar.Child = sdock;

            toneBtn = new Border();
            toneBtn.Width = 34; toneBtn.Margin = new Thickness(2); toneBtn.CornerRadius = new CornerRadius(6);
            toneBtn.Background = Clear;
            toneImg = Pic(22);
            toneBtn.Child = toneImg;
            DockPanel.SetDock(toneBtn, Dock.Right);
            toneBtn.MouseEnter += delegate { toneBtn.Background = TabSel; SetInfoText("Skin tone for emojis (Ctrl+Up / Ctrl+Down)", null); };
            toneBtn.MouseLeave += delegate { toneBtn.Background = Clear; UpdateInfo(); };
            toneBtn.MouseLeftButtonUp += delegate { OpenToneMenu(); };
            sdock.Children.Add(toneBtn);

            clearBtn = new Border();
            clearBtn.Width = 26; clearBtn.Background = Clear; clearBtn.Visibility = Visibility.Collapsed;
            TextBlock x = Text("\u00D7", 18, Dim); x.HorizontalAlignment = HorizontalAlignment.Center;
            clearBtn.Child = x;
            DockPanel.SetDock(clearBtn, Dock.Right);
            clearBtn.MouseLeftButtonUp += delegate { search = ""; RebuildList(true); };
            sdock.Children.Add(clearBtn);

            Path mag = new Path();
            GeometryGroup gg = new GeometryGroup();
            gg.Children.Add(new EllipseGeometry(new Point(8, 8), 5.5, 5.5));
            gg.Children.Add(new LineGeometry(new Point(12.2, 12.2), new Point(17, 17)));
            mag.Data = gg; mag.Stroke = Dim; mag.StrokeThickness = 1.8;
            mag.StrokeStartLineCap = PenLineCap.Round; mag.StrokeEndLineCap = PenLineCap.Round;
            mag.Width = 20; mag.Height = 20; mag.Margin = new Thickness(10, 0, 6, 0);
            DockPanel.SetDock(mag, Dock.Left);
            sdock.Children.Add(mag);

            Grid field = new Grid();
            placeholder = Text("Search emojis", 14, Dim);
            field.Children.Add(placeholder);
            StackPanel line = new StackPanel();
            line.Orientation = Orientation.Horizontal; line.VerticalAlignment = VerticalAlignment.Center;
            searchText = Text("", 14, Fg);
            searchText.TextTrimming = TextTrimming.CharacterEllipsis;
            searchText.MaxWidth = 230;
            caret = new Border();
            caret.Width = 1.5; caret.Height = 18; caret.Background = Accent; caret.Margin = new Thickness(1, 0, 0, 0);
            line.Children.Add(searchText); line.Children.Add(caret);
            field.Children.Add(line);
            sdock.Children.Add(field);
            dock.Children.Add(bar);

            // ---- category tabs ----
            StackPanel tabRow = new StackPanel();
            tabRow.Orientation = Orientation.Horizontal; tabRow.Height = 34; tabRow.Margin = new Thickness(0, 0, 0, 4);
            DockPanel.SetDock(tabRow, Dock.Top);
            for (int i = 0; i < TabCount; i++)
            {
                int idx = i;
                Border t = new Border();
                t.Width = (Store.WinW - 26) / (double)TabCount; t.Height = 34; t.Background = Clear; t.CornerRadius = new CornerRadius(6);
                t.BorderThickness = new Thickness(0, 0, 0, 2); t.BorderBrush = Clear;
                Image im = Pic(20);
                im.Source = Art.Icon(CatIcons[i]);
                t.Child = im;
                t.MouseEnter += delegate { SetInfoText(CatNames[idx], null); };
                t.MouseLeave += delegate { UpdateInfo(); };
                t.MouseLeftButtonUp += delegate { SetCategory(idx); };
                tabs[i] = t;
                tabRow.Children.Add(t);
            }
            dock.Children.Add(tabRow);

            // ---- info bar ----
            info = new Border();
            info.Height = 48; info.Margin = new Thickness(0, 6, 0, 0);
            info.BorderBrush = ChromeBorder; info.BorderThickness = new Thickness(0, 1, 0, 0);
            DockPanel.SetDock(info, Dock.Bottom);
            DockPanel idock = new DockPanel();
            idock.Margin = new Thickness(2, 6, 2, 0);
            infoImg = Pic(32); infoImg.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(infoImg, Dock.Left);
            idock.Children.Add(infoImg);
            StackPanel itext = new StackPanel(); itext.VerticalAlignment = VerticalAlignment.Center;
            infoName = Text("", 14, Fg); infoName.FontWeight = FontWeights.SemiBold; infoName.TextTrimming = TextTrimming.CharacterEllipsis;
            infoHint = Text("", 11, Dim); infoHint.TextTrimming = TextTrimming.CharacterEllipsis; infoHint.Margin = new Thickness(0, 1, 0, 0);
            itext.Children.Add(infoName); itext.Children.Add(infoHint);
            idock.Children.Add(itext);
            // glass (transparency) slider
            glassBox = new Border();
            glassBox.Width = 84; glassBox.Height = 26; glassBox.Background = Clear; glassBox.Margin = new Thickness(6, 0, 18, 0);
            DockPanel.SetDock(glassBox, Dock.Right);
            Grid gl = new Grid();
            Border track = new Border();
            track.Height = 4; track.CornerRadius = new CornerRadius(2); track.Background = FieldBorder;
            track.VerticalAlignment = VerticalAlignment.Center; track.Margin = new Thickness(5, 0, 5, 0);
            glassThumb = new Border();
            glassThumb.Width = 12; glassThumb.Height = 12; glassThumb.CornerRadius = new CornerRadius(6); glassThumb.Background = Accent;
            glassThumb.HorizontalAlignment = HorizontalAlignment.Left; glassThumb.VerticalAlignment = VerticalAlignment.Center;
            gl.Children.Add(track); gl.Children.Add(glassThumb);
            glassBox.Child = gl;
            glassBox.MouseEnter += delegate { SetInfoText("Glass: drag to make the window more transparent", null); };
            glassBox.MouseLeave += delegate { if (!glassDrag) UpdateInfo(); };
            glassBox.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { glassDrag = true; glassBox.CaptureMouse(); SetGlassFromMouse(e.GetPosition(glassBox)); e.Handled = true; };
            glassBox.MouseMove += delegate(object s, MouseEventArgs e) { if (glassDrag) SetGlassFromMouse(e.GetPosition(glassBox)); };
            glassBox.MouseLeftButtonUp += delegate { if (glassDrag) { glassDrag = false; glassBox.ReleaseMouseCapture(); Store.SaveSettings(); UpdateInfo(); } };
            idock.Children.Insert(0, glassBox);
            info.Child = idock;
            dock.Children.Add(info);

            // ---- grid ----
            grid = new EmojiGrid();
            grid.Clicked += OnGridClick;
            grid.HoverChanged += delegate { UpdateInfo(); };
            dock.Children.Add(grid);

            // ---- move the window by dragging its edges / empty areas ----
            chrome.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                object src = e.OriginalSource;
                if (!(src == chrome || src == dock || src == bar || src == info || src == infoName || src == infoHint ||
                      src == infoImg || src == placeholder || src == searchText)) return;
                moving = true; dragStart = Forms.Cursor.Position; startLeft = Left; startTop = Top;
                chrome.CaptureMouse(); e.Handled = true;
            };
            chrome.MouseMove += delegate
            {
                if (!moving) return;
                System.Drawing.Point c = Forms.Cursor.Position;
                Left = startLeft + (c.X - dragStart.X) / scale; Top = startTop + (c.Y - dragStart.Y) / scale;
                SyncRect();
            };
            chrome.MouseLeftButtonUp += delegate { if (moving) { moving = false; chrome.ReleaseMouseCapture(); SyncRect(); } };

            // ---- resize grip (bottom-right corner) ----
            grip = new Border();
            grip.Width = 18; grip.Height = 18; grip.Background = Clear; grip.Cursor = Cursors.SizeNWSE;
            grip.HorizontalAlignment = HorizontalAlignment.Right; grip.VerticalAlignment = VerticalAlignment.Bottom;
            grip.Margin = new Thickness(0, 0, 2, 2);
            Path gp = new Path();
            GeometryGroup ggp = new GeometryGroup();
            ggp.Children.Add(new LineGeometry(new Point(14, 5), new Point(5, 14)));
            ggp.Children.Add(new LineGeometry(new Point(14, 9), new Point(9, 14)));
            gp.Data = ggp; gp.Stroke = Dim; gp.StrokeThickness = 1.3;
            gp.HorizontalAlignment = HorizontalAlignment.Center; gp.VerticalAlignment = VerticalAlignment.Center;
            grip.Child = gp;
            grip.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                resizing = true; dragStart = Forms.Cursor.Position; startW = Width; startH = Height;
                grip.CaptureMouse(); e.Handled = true;
            };
            grip.MouseMove += delegate
            {
                if (!resizing) return;
                System.Drawing.Point c = Forms.Cursor.Position;
                Width = Math.Max(300, Math.Min(720, startW + (c.X - dragStart.X) / scale));
                Height = Math.Max(340, Math.Min(900, startH + (c.Y - dragStart.Y) / scale));
                SyncRect();
            };
            grip.MouseLeftButtonUp += delegate
            {
                if (!resizing) return;
                resizing = false; grip.ReleaseMouseCapture();
                Store.WinW = (int)Width; Store.WinH = (int)Height; Store.SaveSettings(); SyncRect();
            };
            Panel.SetZIndex(grip, 5);
            host.Children.Add(grip);

            // ---- overlay for skin-tone menus (drawn inside the window, so no extra popup window exists) ----
            overlay = new Border();
            overlay.Background = PopBg; overlay.BorderBrush = FieldBorder; overlay.BorderThickness = new Thickness(1);
            overlay.CornerRadius = new CornerRadius(8);
            overlay.HorizontalAlignment = HorizontalAlignment.Left; overlay.VerticalAlignment = VerticalAlignment.Top;
            overlay.Visibility = Visibility.Collapsed;
            overlay.Padding = new Thickness(3);
            overlayRow = new StackPanel(); overlayRow.Orientation = Orientation.Horizontal;
            overlay.Child = overlayRow;
            Panel.SetZIndex(overlay, 10);
            host.Children.Add(overlay);
        }

        void SyncRect()
        {
            Native.RECT r; Native.GetWindowRect(hwnd, out r);
            hook.Rect = r;
        }

        void SetGlassFromMouse(Point pt)
        {
            double w = Math.Max(1, glassBox.ActualWidth - 12);
            double f = Math.Max(0, Math.Min(1, (pt.X - 6) / w));
            Store.Opacity = 25 + (int)Math.Round(f * 75);
            ApplyGlass();
            SetInfoText("Glass: " + Store.Opacity + "% solid", null);
        }

        void ApplyGlass()
        {
            byte a = (byte)Math.Round(255.0 * Store.Opacity / 100.0);
            chrome.Background = new SolidColorBrush(Color.FromArgb(a, 32, 32, 32));
            double f = (Store.Opacity - 25) / 75.0;
            glassThumb.Margin = new Thickness(f * Math.Max(0, glassBox.Width - 12), 0, 0, 0);
        }

        void ResizeTabs()
        {
            double w = Math.Max(20, (Width - 26) / (double)TabCount);
            for (int i = 0; i < TabCount; i++) tabs[i].Width = w;
        }

        // ================= list building =================
        void RebuildList(bool reset)
        {
            List<Entry> list = new List<Entry>();
            int tone = Store.Tone;
            if (search.Length > 0)
            {
                foreach (EmojiItem e in Search.Query(Store.All, search, Store.Visible)) list.Add(Store.MakeEntry(e, tone));
                grid.EmptyText = "No emojis found";
            }
            else if (cat == 0)
            {
                list = Store.RecentEntries();
                grid.EmptyText = "Emojis you insert will show up here";
            }
            else
            {
                int g = CatGroup[cat];
                foreach (EmojiItem e in Store.All)
                    if (e.Group == g && Store.Visible(e)) list.Add(Store.MakeEntry(e, tone));
                grid.EmptyText = "";
            }
            int keep = reset ? 0 : Math.Max(0, grid.Selected);
            grid.SetItems(list, keep, reset);
            UpdateSearchUi();
            UpdateTabs();
            UpdateInfo();
        }

        void UpdateSearchUi()
        {
            searchText.Text = search;
            placeholder.Visibility = search.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            clearBtn.Visibility = search.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            toneImg.Source = Art.Icon(ToneHand(Store.Tone));
        }

        static string ToneHand(int tone)
        {
            return tone == 0 ? "\u270B" : "\u270B" + char.ConvertFromUtf32(0x1F3FA + tone);
        }

        void UpdateTabs()
        {
            for (int i = 0; i < TabCount; i++)
            {
                bool sel = search.Length == 0 && i == cat;
                tabs[i].Background = sel ? TabSel : Clear;
                tabs[i].BorderBrush = sel ? Accent : Clear;
            }
        }

        void SetInfoText(string name, Entry e)
        {
            infoName.Text = name;
            infoHint.Text = "Enter or click inserts  \u2022  picker stays open  \u2022  Esc closes";
            infoImg.Source = e == null ? null : Art.Get(e.Emoji);
        }

        void UpdateInfo()
        {
            if (flashTimer.IsEnabled) return;
            Entry e = null;
            if (grid.Hover >= 0 && grid.Hover < grid.Items.Count) e = grid.Items[grid.Hover];
            else if (grid.Selected >= 0 && grid.Selected < grid.Items.Count) e = grid.Items[grid.Selected];
            if (e != null) { SetInfoText(e.Name, e); return; }
            string head = search.Length > 0 ? "Search results" : CatNames[cat];
            SetInfoText(head, null);
        }

        void Flash(string name, Entry e)
        {
            infoName.Text = name;
            infoImg.Source = Art.Get(e.Emoji);
            infoHint.Text = "Inserted";
            infoHint.Foreground = Accent;
            flashTimer.Stop(); flashTimer.Start();
            flashTimer.Tick -= ResetHint; flashTimer.Tick += ResetHint;
        }

        void ResetHint(object s, EventArgs a) { infoHint.Foreground = Dim; }

        // ================= actions =================
        void SetCategory(int c)
        {
            overlayOpenClose(false);
            search = ""; cat = ((c % TabCount) + TabCount) % TabCount;
            RebuildList(true);
        }

        void InsertEntry(Entry en)
        {
            try { Inserter.Insert(en.Emoji); }
            catch (Exception ex) { Store.Log("insert failed: " + ex.Message); }
            // Recent is stored now but the visible Recent tab is NOT reordered while open,
            // so cells never move under your mouse when you insert several emojis in a row.
            Store.AddRecent(en.Emoji);
            Flash(en.Name, en);
        }

        void OnGridClick(int i, bool right)
        {
            lastActivity = Environment.TickCount;
            if (overlayOpen) { overlayOpenClose(false); return; }
            if (i < 0 || i >= grid.Items.Count) return;
            if (right) OpenVariants(i); else InsertEntry(grid.Items[i]);
        }

        void OpenVariants(int i)
        {
            Entry cur = grid.Items[i];
            if (!cur.Item.HasSkins) { Flash(cur.Name + " (no skin tones)", cur); return; }
            List<Entry> list = new List<Entry>();
            for (int t = 0; t <= 5; t++)
            {
                Entry e = Store.MakeEntry(cur.Item, t);
                if (t > 0 && e.Tone == 0) continue;     // no artwork for that tone
                list.Add(e);
            }
            int start = 0;
            for (int k = 0; k < list.Count; k++) if (list[k].Emoji == cur.Emoji) start = k;
            grid.Select(i);
            ShowOverlay(list, start, grid.CellRect(i), grid, delegate(Entry en) { InsertEntry(en); });
        }

        void OpenToneMenu()
        {
            List<Entry> list = new List<Entry>();
            for (int t = 0; t <= 5; t++)
            {
                Entry e = new Entry(); e.Emoji = ToneHand(t); e.Name = ToneLabels[t]; e.Tone = t; list.Add(e);
            }
            Rect r = new Rect(0, 0, toneBtn.ActualWidth, toneBtn.ActualHeight);
            ShowOverlay(list, Store.Tone, r, toneBtn, delegate(Entry en) { SetTone(en.Tone); });
        }

        void SetTone(int t)
        {
            Store.Tone = ((t % 6) + 6) % 6;
            Store.SaveSettings();
            RebuildList(false);
        }

        void ShowOverlay(List<Entry> list, int start, Rect anchor, UIElement anchorOwner, Action<Entry> pick)
        {
            overlayOpenClose(false);
            overlayEntries = list; overlayPick = pick; overlayIndex = start;
            overlayRow.Children.Clear();
            overlayCells = new List<Border>();
            for (int i = 0; i < list.Count; i++)
            {
                int idx = i;
                Border c = new Border();
                c.Width = 36; c.Height = 36; c.CornerRadius = new CornerRadius(6); c.Background = Clear;
                Image im = Pic(26);
                im.Source = Art.Icon(list[i].Emoji) ?? Art.Get(list[i].Emoji);
                c.Child = im;
                c.MouseEnter += delegate { overlayIndex = idx; RefreshOverlay(); };
                c.MouseLeftButtonUp += delegate { PickOverlay(idx); };
                overlayCells.Add(c);
                overlayRow.Children.Add(c);
            }
            double w = list.Count * 36 + 8, h = 44;
            Point p = anchorOwner.TranslatePoint(new Point(anchor.X, anchor.Y), host);
            double x = p.X + anchor.Width / 2 - w / 2;
            x = Math.Max(6, Math.Min(x, Width - w - 8));
            double y = p.Y + anchor.Height + 2;
            if (y + h > Height - 8) y = p.Y - h - 2;
            overlay.Margin = new Thickness(x, Math.Max(4, y), 0, 0);
            overlay.Visibility = Visibility.Visible;
            overlayOpen = true;
            RefreshOverlay();
        }

        void RefreshOverlay()
        {
            for (int i = 0; i < overlayCells.Count; i++)
                overlayCells[i].Background = i == overlayIndex ? TabSel : Clear;
            if (overlayIndex >= 0 && overlayIndex < overlayEntries.Count)
                SetInfoText(overlayEntries[overlayIndex].Name, overlayEntries[overlayIndex]);
        }

        void PickOverlay(int idx)
        {
            if (!overlayOpen || idx < 0 || idx >= overlayEntries.Count) return;
            Entry en = overlayEntries[idx];
            Action<Entry> p = overlayPick;
            overlayOpenClose(false);
            if (p != null) p(en);
        }

        void overlayOpenClose(bool open)
        {
            if (!open && overlayOpen)
            {
                overlayOpen = false;
                overlay.Visibility = Visibility.Collapsed;
                overlayRow.Children.Clear();
                UpdateInfo();
            }
        }

        // ================= keyboard (routed by InputHook) =================
        void OnKey(KeyCmd c)
        {
            if (!IsVisible || prewarming) return;
            lastActivity = Environment.TickCount;
            if (overlayOpen)
            {
                switch (c.Cmd)
                {
                    case Cmd.Left: overlayIndex = Math.Max(0, overlayIndex - 1); RefreshOverlay(); break;
                    case Cmd.Right: overlayIndex = Math.Min(overlayEntries.Count - 1, overlayIndex + 1); RefreshOverlay(); break;
                    case Cmd.Enter: case Cmd.ShiftEnter: PickOverlay(overlayIndex); break;
                    case Cmd.Escape: case Cmd.Up: case Cmd.Down: overlayOpenClose(false); break;
                }
                return;
            }
            int n = grid.Items.Count, s = grid.Selected;
            switch (c.Cmd)
            {
                case Cmd.Escape: HidePicker(); break;
                case Cmd.Left: if (n > 0) grid.Select(Math.Max(0, s - 1)); UpdateInfo(); break;
                case Cmd.Right: if (n > 0) grid.Select(Math.Min(n - 1, s + 1)); UpdateInfo(); break;
                case Cmd.Up: if (n > 0 && s - grid.Cols >= 0) grid.Select(s - grid.Cols); UpdateInfo(); break;
                case Cmd.Down:
                    if (n > 0)
                    {
                        if (s + grid.Cols < n) grid.Select(s + grid.Cols);
                        else if (s / grid.Cols < (n - 1) / grid.Cols) grid.Select(n - 1);
                    }
                    UpdateInfo(); break;
                case Cmd.PageUp: if (n > 0) grid.Select(Math.Max(0, s - grid.Cols * 6)); UpdateInfo(); break;
                case Cmd.PageDown: if (n > 0) grid.Select(Math.Min(n - 1, s + grid.Cols * 6)); UpdateInfo(); break;
                case Cmd.Home: if (n > 0) grid.Select(0); UpdateInfo(); break;
                case Cmd.End: if (n > 0) grid.Select(n - 1); UpdateInfo(); break;
                case Cmd.Enter: if (n > 0 && s >= 0) InsertEntry(grid.Items[s]); break;
                case Cmd.ShiftEnter: if (n > 0 && s >= 0) OpenVariants(s); break;
                case Cmd.NextCat: SetCategory(search.Length > 0 ? cat : cat + 1); break;
                case Cmd.PrevCat: SetCategory(search.Length > 0 ? cat : cat - 1); break;
                case Cmd.Category: SetCategory(c.N); break;
                case Cmd.ToneNext: SetTone(Store.Tone + 1); break;
                case Cmd.TonePrev: SetTone(Store.Tone - 1); break;
                case Cmd.Backspace:
                    if (search.Length > 0) { search = search.Substring(0, search.Length - 1); RebuildList(true); }
                    break;
                case Cmd.ClearAll:
                    if (search.Length > 0) { search = ""; RebuildList(true); }
                    break;
                case Cmd.Char:
                    if (c.Ch == ' ' && search.Length == 0) break;
                    if (search.Length < 40) { search += c.Ch; RebuildList(true); }
                    break;
            }
        }

        // ================= show / hide =================
        void OnForeground(IntPtr fg)
        {
            if (!IsVisible || prewarming || fg == IntPtr.Zero || fg == hwnd) return;
            uint pid;
            Native.GetWindowThreadProcessId(fg, out pid);
            if (pid == ownPid) return;   // our own tray menu etc.
            if (Environment.TickCount - PanelGuard.LastActive < 2500) return;   // Windows panel was just closed by the guard
            if (Environment.TickCount - guardUntil < 0) return;   // right after Win+.: the Windows panel may flash in, the guard closes it
            if (fg == target) return;
            if (Environment.TickCount - shownTick < 400) { target = fg; return; }          // settling right after opening
            HidePicker();                                                                    // you switched to another window
        }

        void PositionNearCursor()
        {
            System.Drawing.Point cur = Forms.Cursor.Position;
            System.Drawing.Rectangle wa = Forms.Screen.FromPoint(cur).WorkingArea;
            int wpx = (int)Math.Ceiling(Width * scale), hpx = (int)Math.Ceiling(Height * scale);
            int x = cur.X + 14, y = cur.Y + 14;
            if (x + wpx > wa.Right) x = cur.X - wpx - 14;
            if (x < wa.Left) x = wa.Left + 4;
            if (y + hpx > wa.Bottom) y = cur.Y - hpx - 14;
            if (y < wa.Top) y = wa.Top + 4;
            Left = x / scale; Top = y / scale;
        }

        public bool IsOpen { get { return IsVisible && !prewarming; } }

        DispatcherTimer guardTimer;
        int guardUntil;
        IntPtr realTarget;
        bool refreshTarget;

        void GuardTick(object s, EventArgs a)
        {
            if (Environment.TickCount - guardUntil > 0) { guardTimer.Stop(); return; }
            if (PanelGuard.CloseWindowsPanel()) { refreshTarget = true; return; }
            if (refreshTarget)   // panel is gone: the foreground is your app again, insert there
            {
                IntPtr fg = Native.GetForegroundWindow();
                uint pid;
                Native.GetWindowThreadProcessId(fg, out pid);
                if (fg != IntPtr.Zero && fg != hwnd && pid != ownPid) { target = fg; refreshTarget = false; }
            }
        }

        void StartGuard()
        {
            if (guardTimer == null)
            {
                guardTimer = new DispatcherTimer();
                guardTimer.Interval = TimeSpan.FromMilliseconds(100);
                guardTimer.Tick += GuardTick;
            }
            guardUntil = Environment.TickCount + 1500;
            guardTimer.Stop(); guardTimer.Start();
        }

        public void Toggle()
        {
            realTarget = IsOpen ? realTarget : Native.GetForegroundWindow();
            StartGuard();
            if (IsOpen) HidePicker(); else ShowPicker();
        }

        public void ShowPicker()
        {
            if (IsOpen) return;
            prewarming = false;
            idleTimer.Stop();
            target = Native.GetForegroundWindow();
            PositionNearCursor();
            search = ""; overlayOpenClose(false);
            cat = Store.RecentEntries().Count > 0 ? 0 : 1;
            RebuildList(true);
            shownTick = Environment.TickCount; lastActivity = shownTick;
            caret.Visibility = Visibility.Visible; caretTimer.Start();
            if (!IsVisible) Show();
            SyncRect();
            hook.SetCapture(true);
        }

        public void HidePicker()
        {
            if (!IsVisible) return;
            moving = resizing = glassDrag = false;
            hook.SetCapture(false);
            caretTimer.Stop(); flashTimer.Stop();
            overlayOpenClose(false);
            Hide();
            idleTimer.Stop(); idleTimer.Start();
        }

        // Render once off-screen at start-up so the first real open is instant.
        public void Prewarm()
        {
            prewarming = true;
            Left = -20000; Top = -20000;
            cat = 1; search = "";
            RebuildList(true);
            Show();
            UpdateLayout();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
            {
                if (prewarming) { Hide(); prewarming = false; idleTimer.Stop(); idleTimer.Start(); }
            }));
        }

        public void DataChanged()
        {
            if (IsOpen) RebuildList(false);
        }

        void ReleaseMemory()
        {
            infoImg.Source = null;
            Art.Trim();
        }
    }
}
