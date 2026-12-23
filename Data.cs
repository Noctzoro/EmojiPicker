// EmojiPicker by Rohan Kumar - data layer (emoji list, search, settings, auto-update).
// Pure .NET (no WPF types) so it can be unit-tested outside Windows.
// C# 5 only: this is compiled by the csc.exe that ships with Windows.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace EmojiPicker
{
    public class EmojiItem
    {
        public string Unicode;       // default (un-toned) emoji, exact string that gets inserted
        public string Label;         // CLDR short name, e.g. "waving hand"
        public string LabelLower;
        public string TagsLower;     // keywords joined by space
        public string[] LabelWords;
        public string[] TagWords;
        public int Group;            // emojibase group 0..9
        public int Order;            // position in emojibase order
        public string[] Skins;       // exactly 5 entries (tone 1..5), null where none
        public bool HasSkins;

        public void Prepare(string tags)
        {
            LabelLower = Label.ToLowerInvariant();
            TagsLower = tags.ToLowerInvariant();
            LabelWords = Search.SplitWords(LabelLower);
            TagWords = TagsLower.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            HasSkins = false;
            if (Skins == null) Skins = new string[5];
            for (int i = 0; i < 5; i++) if (!string.IsNullOrEmpty(Skins[i])) HasSkins = true;
        }
    }

    // One cell of the grid: the exact emoji that will be inserted + its accurate name.
    public class Entry
    {
        public string Emoji;
        public string Name;
        public EmojiItem Item;
        public int Tone;        // 0 = default, 1..5 = skin tone variant
    }

    public static class Search
    {
        public static string[] SplitWords(string s)
        {
            List<string> w = new List<string>();
            StringBuilder cur = new StringBuilder();
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c)) cur.Append(c);
                else if (cur.Length > 0) { w.Add(cur.ToString()); cur.Length = 0; }
            }
            if (cur.Length > 0) w.Add(cur.ToString());
            return w.ToArray();
        }

        static int TokenScore(EmojiItem e, string t)
        {
            if (e.LabelLower == t) return 100;
            if (e.LabelLower.StartsWith(t, StringComparison.Ordinal)) return 90;
            int best = -1;
            foreach (string w in e.LabelWords)
                if (w.StartsWith(t, StringComparison.Ordinal)) { best = 80; break; }
            if (best >= 80) return best;
            foreach (string w in e.TagWords)
            {
                if (w == t) { best = Math.Max(best, 70); break; }
                if (w.StartsWith(t, StringComparison.Ordinal)) best = Math.Max(best, 55);
            }
            if (best >= 70) return best;
            if (t.Length >= 3)
            {
                if (e.LabelLower.IndexOf(t, StringComparison.Ordinal) >= 0) best = Math.Max(best, 40);
                else if (e.TagsLower.IndexOf(t, StringComparison.Ordinal) >= 0) best = Math.Max(best, 25);
            }
            return best;
        }

        sealed class Hit { public EmojiItem E; public int Score; }

        // Every word of the query must match; best matches first, then emojibase order.
        public static List<EmojiItem> Query(List<EmojiItem> all, string query, Predicate<EmojiItem> visible)
        {
            string q = (query ?? "").Trim().ToLowerInvariant();
            string[] tokens = q.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            List<Hit> hits = new List<Hit>();
            if (tokens.Length == 0) return new List<EmojiItem>();
            foreach (EmojiItem e in all)
            {
                if (visible != null && !visible(e)) continue;
                int total = 0; bool ok = true;
                foreach (string t in tokens)
                {
                    int s = TokenScore(e, t);
                    if (s < 0) { ok = false; break; }
                    total += s;
                }
                if (ok) { Hit h = new Hit(); h.E = e; h.Score = total; hits.Add(h); }
            }
            hits.Sort(delegate(Hit a, Hit b)
            {
                if (a.Score != b.Score) return b.Score.CompareTo(a.Score);
                return a.E.Order.CompareTo(b.E.Order);
            });
            List<EmojiItem> res = new List<EmojiItem>(hits.Count);
            foreach (Hit h in hits) res.Add(h.E);
            return res;
        }
    }

    // Maps emoji -> normalized key (hex code points joined by '-', FE0F removed) and
    // knows which emojis have artwork (embedded atlas or downloaded to disk).
    public static class ArtIndex
    {
        public static Dictionary<string, int[]> Map = new Dictionary<string, int[]>(); // key -> {page,x,y}
        public static HashSet<string> Disk = new HashSet<string>();
        public static string DiskDir;

        public static string Key(string emoji)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < emoji.Length; i++)
            {
                int cp = char.ConvertToUtf32(emoji, i);
                if (cp > 0xFFFF) i++;
                if (cp == 0xFE0F) continue;
                if (sb.Length > 0) sb.Append('-');
                sb.Append(cp.ToString("X4"));
            }
            return sb.ToString();
        }

        public static void LoadMap(string tsv)
        {
            Dictionary<string, int[]> m = new Dictionary<string, int[]>();
            foreach (string line in tsv.Split('\n'))
            {
                string[] f = line.TrimEnd('\r').Split('\t');
                int p, x, y;
                if (f.Length == 4 && int.TryParse(f[1], out p) && int.TryParse(f[2], out x) && int.TryParse(f[3], out y))
                    m[f[0]] = new int[] { p, x, y };
            }
            Map = m;
        }

        public static void ScanDisk(string dir)
        {
            DiskDir = dir;
            HashSet<string> s = new HashSet<string>();
            try
            {
                if (Directory.Exists(dir))
                    foreach (string f in Directory.GetFiles(dir, "*.png"))
                        s.Add(Path.GetFileNameWithoutExtension(f).ToUpperInvariant());
            }
            catch { }
            Disk = s;
        }

        public static bool Has(string emoji)
        {
            string k = Key(emoji);
            return Map.ContainsKey(k) || Disk.Contains(k);
        }
    }

    public class UpdateResult
    {
        public bool Ok;
        public bool Skipped;
        public string Message;
        public int Total;
        public int Added;
    }

    public static class Store
    {
        public static string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EmojiPicker");
        public static List<EmojiItem> All = new List<EmojiItem>();
        public static Dictionary<string, EmojiItem> ByEmoji = new Dictionary<string, EmojiItem>();
        public static Dictionary<string, int> ToneOf = new Dictionary<string, int>();
        public static List<string> Recents = new List<string>();
        public static int Tone = 0;              // default skin tone 0..5
        public static int InsertMode = 0;        // 0 = type directly (SendInput), 1 = paste via clipboard
        public static int Opacity = 94;          // glass: window background opacity in percent (25..100)
        public static int WinW = 384, WinH = 468; // picker size (DIPs), remembered
        public static bool ShowTray = false;     // tray icon hidden by default: runs silently in the background
        public static bool AutoStart = true;     // start with Windows (re-registered at every launch)
        public static bool FetchArt = true;      // download artwork for brand-new emojis
        public static DateTime LastUpdateOk = DateTime.MinValue;   // UTC
        public static DateTime LastTry = DateTime.MinValue;        // UTC, memory only
        public static string DataStamp = "embedded";
        public static Action<Action> Post = delegate(Action a) { a(); };   // marshals to the UI thread
        public const int MaxRecents = 100;
        public static readonly string[] ToneNames = new string[] { "light", "medium-light", "medium", "medium-dark", "dark" };
        static readonly string[] Urls = new string[] {
            "https://cdn.jsdelivr.net/npm/emojibase-data@latest/en/compact.json",
            "https://unpkg.com/emojibase-data@latest/en/compact.json" };
        static readonly object fileLock = new object();

        static string P(string n) { return Path.Combine(Dir, n); }

        static Store()
        {
            // The app is built without a target-framework attribute, so .NET would otherwise
            // default to old TLS and every HTTPS download would silently fail. Force TLS 1.2.
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768 | SecurityProtocolType.Tls;
            }
            catch { }
        }

        public static void Log(string msg)
        {
            try
            {
                lock (fileLock)
                {
                    Directory.CreateDirectory(Dir);
                    string f = P("log.txt");
                    if (File.Exists(f) && new FileInfo(f).Length > 100000) File.Delete(f);
                    File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + "\r\n", Encoding.UTF8);
                }
            }
            catch { }
        }

        // ---------- loading ----------
        public static void Load()
        {
            try { Directory.CreateDirectory(Dir); } catch { }
            LoadSettings();
            bool ok = false;
            string cached = P("emojis-cached.tsv");
            try
            {
                if (File.Exists(cached)) ok = LoadTsv(File.ReadAllText(cached, Encoding.UTF8));
                if (ok) DataStamp = "cached " + File.GetLastWriteTime(cached).ToString("d MMM yyyy");
            }
            catch { ok = false; }
            if (!ok)
            {
                string embedded = ReadResourceText("emojis.tsv");
                if (embedded != null && LoadTsv(embedded)) DataStamp = "built-in";
            }
            string atlas = ReadResourceText("atlas.tsv");
            if (atlas != null) ArtIndex.LoadMap(atlas);
            ArtIndex.ScanDisk(P("art"));
        }

        public static string ReadResourceText(string suffix)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            foreach (string name in asm.GetManifestResourceNames())
            {
                if (name.EndsWith(suffix))
                {
                    using (Stream s = asm.GetManifestResourceStream(name))
                    using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                        return r.ReadToEnd();
                }
            }
            return null;
        }

        // v2 format: first line "#v2", then unicode \t label \t group \t tags \t skins(5, '|' separated)
        public static bool LoadTsv(string text)
        {
            if (text == null || !text.StartsWith("#v2")) return false;
            List<EmojiItem> list = new List<EmojiItem>();
            int order = 0;
            string[] rows = text.Split('\n');
            for (int ri = 1; ri < rows.Length; ri++)     // row 0 is the "#v2" header (a keycap emoji can start with '#')
            {
                string raw = rows[ri];
                if (raw.Length < 3) continue;
                string[] f = raw.TrimEnd('\r').Split('\t');
                if (f.Length < 3) continue;
                int g; if (!int.TryParse(f[2], out g)) continue;
                EmojiItem e = new EmojiItem();
                e.Unicode = f[0]; e.Label = f[1]; e.Group = g; e.Order = order++;
                e.Skins = new string[5];
                if (f.Length > 4 && f[4].Length > 0)
                {
                    string[] s = f[4].Split('|');
                    for (int i = 0; i < 5 && i < s.Length; i++) e.Skins[i] = s[i].Length > 0 ? s[i] : null;
                }
                e.Prepare(f.Length > 3 ? f[3] : "");
                list.Add(e);
            }
            if (list.Count < 500) return false;
            SetAll(list);
            return true;
        }

        public static void SetAll(List<EmojiItem> list)
        {
            All = list;
            Dictionary<string, EmojiItem> by = new Dictionary<string, EmojiItem>();
            Dictionary<string, int> tn = new Dictionary<string, int>();
            foreach (EmojiItem e in list)
            {
                by[e.Unicode] = e;
                for (int i = 0; i < 5; i++)
                    if (e.Skins[i] != null && !by.ContainsKey(e.Skins[i])) { by[e.Skins[i]] = e; tn[e.Skins[i]] = i + 1; }
            }
            ByEmoji = by; ToneOf = tn;
        }

        public static string ToTsv(List<EmojiItem> list)
        {
            StringBuilder sb = new StringBuilder("#v2\n");
            foreach (EmojiItem e in list)
            {
                bool any = e.HasSkins;
                sb.Append(e.Unicode).Append('\t').Append(e.Label).Append('\t').Append(e.Group)
                  .Append('\t').Append(e.TagsLower).Append('\t')
                  .Append(any ? string.Join("|", Array.ConvertAll<string, string>(e.Skins, delegate(string s) { return s ?? ""; })) : "")
                  .Append('\n');
            }
            return sb.ToString();
        }

        static int UniformTone(string s)
        {
            int tone = 0;
            for (int i = 0; i < s.Length; i++)
            {
                int cp = char.ConvertToUtf32(s, i);
                if (cp > 0xFFFF) i++;
                if (cp >= 0x1F3FB && cp <= 0x1F3FF)
                {
                    int t = cp - 0x1F3FA;
                    if (tone != 0 && tone != t) return -1;   // mixed tones: ignore
                    tone = t;
                }
            }
            return tone;
        }

        // JavaScriptSerializer returns arrays as object[] or ArrayList depending on the call; accept both.
        static List<object> AsList(object o)
        {
            if (o == null || o is string || o is System.Collections.IDictionary) return null;
            System.Collections.IEnumerable en = o as System.Collections.IEnumerable;
            if (en == null) return null;
            List<object> r = new List<object>();
            foreach (object x in en) r.Add(x);
            return r;
        }

        static void AddTag(StringBuilder sb, HashSet<string> seen, string tag)
        {
            if (string.IsNullOrEmpty(tag)) return;
            tag = tag.ToLowerInvariant();
            if (!seen.Add(tag)) return;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(tag);
        }

        // Parse emojibase compact.json (same rules as the embedded emojis.tsv was built with).
        public static List<EmojiItem> ParseJson(string json)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            ser.RecursionLimit = 100;
            List<object> raw = AsList(ser.DeserializeObject(json));
            List<EmojiItem> list = new List<EmojiItem>();
            if (raw == null) return list;
            int order = 0;
            foreach (object o in raw)
            {
                IDictionary<string, object> d = o as IDictionary<string, object>;
                if (d == null || !d.ContainsKey("group") || !d.ContainsKey("unicode") || d["group"] == null) continue;
                int g = Convert.ToInt32(d["group"]);
                if (g == 2) continue;                       // skin-tone / hair components
                EmojiItem e = new EmojiItem();
                e.Unicode = (string)d["unicode"];
                e.Label = d.ContainsKey("label") ? (string)d["label"] : "";
                e.Group = g; e.Order = order++;
                StringBuilder tags = new StringBuilder();
                HashSet<string> seen = new HashSet<string>();
                List<object> tl = d.ContainsKey("tags") ? AsList(d["tags"]) : null;
                if (tl != null) foreach (object x in tl) AddTag(tags, seen, x as string);
                if (d.ContainsKey("emoticon") && d["emoticon"] != null)
                {
                    AddTag(tags, seen, d["emoticon"] as string);
                    List<object> ea = AsList(d["emoticon"]);
                    if (ea != null) foreach (object x in ea) AddTag(tags, seen, x as string);
                }
                e.Skins = new string[5];
                List<object> sk = d.ContainsKey("skins") ? AsList(d["skins"]) : null;
                if (sk != null)
                    foreach (object so in sk)
                    {
                        IDictionary<string, object> sd = so as IDictionary<string, object>;
                        if (sd == null || !sd.ContainsKey("unicode")) continue;
                        string su = (string)sd["unicode"];
                        int tone = UniformTone(su);
                        if (tone >= 1 && tone <= 5 && e.Skins[tone - 1] == null) e.Skins[tone - 1] = su;
                    }
                e.Prepare(tags.ToString());
                list.Add(e);
            }
            return list;
        }

        // ---------- entries for the grid ----------
        static string Cap(string t)
        {
            if (string.IsNullOrEmpty(t)) return t;
            return char.ToUpperInvariant(t[0]) + t.Substring(1);
        }

        // The exact emoji + accurate name to show/insert for an item at a given skin tone.
        // If the chosen skin variant has no artwork, the plain emoji is used (what you see is what you insert).
        public static Entry MakeEntry(EmojiItem e, int tone)
        {
            Entry r = new Entry(); r.Item = e;
            if (tone >= 1 && tone <= 5 && e.Skins[tone - 1] != null && ArtIndex.Has(e.Skins[tone - 1]))
            {
                r.Emoji = e.Skins[tone - 1]; r.Tone = tone;
                r.Name = Cap(e.Label) + ": " + ToneNames[tone - 1] + " skin tone";
            }
            else { r.Emoji = e.Unicode; r.Tone = 0; r.Name = Cap(e.Label); }
            return r;
        }

        public static bool Visible(EmojiItem e) { return ArtIndex.Has(e.Unicode); }

        public static List<Entry> RecentEntries()
        {
            List<Entry> res = new List<Entry>();
            foreach (string u in Recents)
            {
                EmojiItem e; int tone;
                if (!ByEmoji.TryGetValue(u, out e)) continue;
                if (!ArtIndex.Has(u)) continue;
                Entry r = new Entry(); r.Item = e; r.Emoji = u;
                if (ToneOf.TryGetValue(u, out tone) && u != e.Unicode)
                { r.Tone = tone; r.Name = Cap(e.Label) + ": " + ToneNames[tone - 1] + " skin tone"; }
                else { r.Tone = 0; r.Name = Cap(e.Label); }
                res.Add(r);
            }
            return res;
        }

        public static void AddRecent(string emoji)
        {
            Recents.Remove(emoji);
            Recents.Insert(0, emoji);
            while (Recents.Count > MaxRecents) Recents.RemoveAt(Recents.Count - 1);
            SaveSettings();
        }

        // ---------- settings ----------
        static void LoadSettings()
        {
            try
            {
                string f = P("settings.txt");
                if (!File.Exists(f) || new FileInfo(f).Length < 5) f = P("settings.bak");   // main file missing/damaged: use the backup
                if (!File.Exists(f)) return;
                foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
                {
                    string[] kv = line.Split(new char[] { '=' }, 2);
                    if (kv.Length != 2) continue;
                    int iv; long lv;
                    switch (kv[0])
                    {
                        case "tone": if (int.TryParse(kv[1], out iv) && iv >= 0 && iv <= 5) Tone = iv; break;
                        case "insertMode": if (int.TryParse(kv[1], out iv) && (iv == 0 || iv == 1)) InsertMode = iv; break;
                        case "fetchArt": FetchArt = kv[1] != "0"; break;
                        case "showTray": ShowTray = kv[1] == "1"; break;
                        case "autoStart": AutoStart = kv[1] != "0"; break;
                        case "opacity": if (int.TryParse(kv[1], out iv)) Opacity = Math.Max(25, Math.Min(100, iv)); break;
                        case "winW": if (int.TryParse(kv[1], out iv)) WinW = Math.Max(300, Math.Min(720, iv)); break;
                        case "winH": if (int.TryParse(kv[1], out iv)) WinH = Math.Max(340, Math.Min(900, iv)); break;
                        case "lastUpdateUtc":
                            if (long.TryParse(kv[1], out lv)) LastUpdateOk = new DateTime(lv, DateTimeKind.Utc);
                            break;
                        case "recents":
                            Recents = new List<string>();
                            if (kv[1].Length > 0)
                                foreach (string u in kv[1].Split('|'))
                                {
                                    string t = u.Trim();
                                    if (t.Length > 0 && !Recents.Contains(t)) Recents.Add(t);
                                    if (Recents.Count >= MaxRecents) break;
                                }
                            break;
                    }
                }
            }
            catch { }
        }

        public static void SaveSettings()
        {
            try
            {
                lock (fileLock)
                {
                    Directory.CreateDirectory(Dir);
                    string text = "tone=" + Tone + "\ninsertMode=" + InsertMode + "\nfetchArt=" + (FetchArt ? 1 : 0) + "\nshowTray=" + (ShowTray ? 1 : 0) + "\nautoStart=" + (AutoStart ? 1 : 0) + "\nopacity=" + Opacity + "\nwinW=" + WinW + "\nwinH=" + WinH +
                        "\nlastUpdateUtc=" + LastUpdateOk.Ticks +
                        "\nrecents=" + string.Join("|", Recents.ToArray()) + "\n";
                    // write a temp file first, keep the previous good file as .bak, then replace: a crash or
                    // power cut at any moment can never lose the recents
                    string main = P("settings.txt");
                    string tmp = main + ".tmp";
                    File.WriteAllText(tmp, text, new UTF8Encoding(false));
                    if (File.Exists(main)) File.Copy(main, P("settings.bak"), true);
                    File.Copy(tmp, main, true);
                    File.Delete(tmp);
                }
            }
            catch { }
        }

        static void AtomicWrite(string path, string text)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        // ---------- auto-update (emoji data) ----------
        public static byte[] Download(string url, int timeoutMs)
        {
            HttpWebRequest rq = (HttpWebRequest)WebRequest.Create(url);
            rq.Timeout = timeoutMs; rq.ReadWriteTimeout = timeoutMs;
            rq.UserAgent = "EmojiPicker/2.0";
            rq.AllowAutoRedirect = true;
            using (WebResponse rs = rq.GetResponse())
            using (Stream s = rs.GetResponseStream())
            {
                MemoryStream ms = new MemoryStream();
                byte[] buf = new byte[65536]; int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                return ms.ToArray();
            }
        }

        // Runs in the background. 'done' is called on the UI thread (via Post) with the outcome.
        public static void CheckForUpdate(bool force, Action<UpdateResult> done)
        {
            if (!force)
            {
                if ((DateTime.UtcNow - LastUpdateOk).TotalDays < 7 || (DateTime.UtcNow - LastTry).TotalHours < 6)
                {
                    UpdateResult sk = new UpdateResult(); sk.Skipped = true; sk.Ok = true;
                    if (done != null) done(sk);
                    return;
                }
            }
            LastTry = DateTime.UtcNow;
            Thread t = new Thread(delegate()
            {
                UpdateResult res = new UpdateResult();
                try
                {
                    List<EmojiItem> fresh = null; string lastErr = "";
                    List<string> urlList = new List<string>(Urls);
                    string testUrl = Environment.GetEnvironmentVariable("EMOJIPICKER_DATA_URL");   // test hook
                    if (!string.IsNullOrEmpty(testUrl)) urlList.Insert(0, testUrl);
                    foreach (string url in urlList)
                    {
                        try
                        {
                            string json = Encoding.UTF8.GetString(Download(url, 20000));
                            List<EmojiItem> l = ParseJson(json);
                            if (l.Count >= 500) { fresh = l; break; }
                            lastErr = "unexpected data from " + url;
                        }
                        catch (Exception ex) { lastErr = url + ": " + ex.Message; }
                    }
                    if (fresh == null)
                    {
                        res.Ok = false; res.Message = "Could not reach the emoji data servers (offline?)";
                        Log("update failed: " + lastErr);
                    }
                    else
                    {
                        lock (fileLock)
                        {
                            Directory.CreateDirectory(Dir);
                            AtomicWrite(P("emojis-cached.tsv"), ToTsv(fresh));
                        }
                        HashSet<string> old = new HashSet<string>();
                        foreach (EmojiItem e in All) old.Add(e.Unicode);
                        int added = 0;
                        foreach (EmojiItem e in fresh) if (!old.Contains(e.Unicode)) added++;
                        res.Ok = true; res.Total = fresh.Count; res.Added = added;
                        res.Message = added > 0
                            ? "Emoji data updated: " + added + " new emoji(s), " + fresh.Count + " total."
                            : "Emoji data is up to date (" + fresh.Count + " emojis).";
                        List<EmojiItem> keep = fresh;
                        Post(delegate()
                        {
                            SetAll(keep);
                            LastUpdateOk = DateTime.UtcNow; DataStamp = "updated " + DateTime.Now.ToString("d MMM yyyy");
                            SaveSettings();
                        });
                        Log("update ok: " + fresh.Count + " emojis, " + added + " new");
                    }
                }
                catch (Exception ex) { res.Ok = false; res.Message = "Update failed: " + ex.Message; Log("update error: " + ex); }
                Post(delegate() { if (done != null) done(res); });
            });
            t.IsBackground = true; t.Name = "EmojiUpdate"; t.Start();
        }

        // ---------- artwork for brand-new emojis (no Microsoft artwork exists for them yet) ----------
        static Dictionary<string, long> missingArt = null;

        static string TwemojiName(string emoji)
        {
            List<string> parts = new List<string>(); bool zwj = false;
            for (int i = 0; i < emoji.Length; i++)
            {
                int cp = char.ConvertToUtf32(emoji, i);
                if (cp > 0xFFFF) i++;
                if (cp == 0x200D) zwj = true;
                parts.Add(cp.ToString("x"));
            }
            if (!zwj) parts.RemoveAll(delegate(string p) { return p == "fe0f"; });
            return string.Join("-", parts.ToArray());
        }

        static void LoadMissingArt()
        {
            missingArt = new Dictionary<string, long>();
            try
            {
                string f = P("art-missing.txt");
                if (!File.Exists(f)) return;
                foreach (string line in File.ReadAllLines(f))
                {
                    string[] kv = line.Split('\t'); long v;
                    if (kv.Length == 2 && long.TryParse(kv[1], out v)) missingArt[kv[0]] = v;
                }
            }
            catch { }
        }

        static void SaveMissingArt()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, long> kv in missingArt) sb.Append(kv.Key).Append('\t').Append(kv.Value).Append('\n');
                lock (fileLock) { Directory.CreateDirectory(Dir); AtomicWrite(P("art-missing.txt"), sb.ToString()); }
            }
            catch { }
        }

        static bool IsPng(byte[] b)
        {
            return b != null && b.Length > 100 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;
        }

        // Downloads Twemoji (CC-BY 4.0) artwork for emojis that have none. Background thread.
        public static void FetchMissingArt(Action done)
        {
            if (!FetchArt) return;
            List<EmojiItem> todo = new List<EmojiItem>();
            foreach (EmojiItem e in All) if (!ArtIndex.Has(e.Unicode)) todo.Add(e);
            if (todo.Count == 0) return;
            Thread t = new Thread(delegate()
            {
                try
                {
                    if (missingArt == null) LoadMissingArt();
                    string dir = P("art");
                    Directory.CreateDirectory(dir);
                    bool gotAny = false;
                    foreach (EmojiItem e in todo)
                    {
                        string key = ArtIndex.Key(e.Unicode);
                        long when;
                        if (missingArt.TryGetValue(key, out when) &&
                            (DateTime.UtcNow - new DateTime(when, DateTimeKind.Utc)).TotalDays < 3) continue;
                        string name = TwemojiName(e.Unicode);
                        string[] urls = new string[] {
                            "https://cdn.jsdelivr.net/gh/jdecked/twemoji@latest/assets/72x72/" + name + ".png",
                            "https://raw.githubusercontent.com/jdecked/twemoji/main/assets/72x72/" + name + ".png" };
                        bool saved = false, notFound = false, netErr = false;
                        foreach (string url in urls)
                        {
                            try
                            {
                                byte[] b = Download(url, 15000);
                                if (IsPng(b)) { File.WriteAllBytes(Path.Combine(dir, key + ".png"), b); saved = true; break; }
                            }
                            catch (WebException wex)
                            {
                                HttpWebResponse r = wex.Response as HttpWebResponse;
                                if (r != null && r.StatusCode == HttpStatusCode.NotFound) notFound = true; else netErr = true;
                            }
                            catch { netErr = true; }
                        }
                        if (saved) { gotAny = true; missingArt.Remove(key); Log("artwork downloaded: " + e.Label); }
                        else if (notFound && !netErr) missingArt[key] = DateTime.UtcNow.Ticks;
                    }
                    SaveMissingArt();
                    if (gotAny)
                    {
                        ArtIndex.ScanDisk(P("art"));
                        Post(delegate() { if (done != null) done(); });
                    }
                }
                catch (Exception ex) { Log("art fetch error: " + ex.Message); }
            });
            t.IsBackground = true; t.Name = "EmojiArt"; t.Start();
        }
    }
}
