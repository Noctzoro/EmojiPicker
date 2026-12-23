# Build report

Honest summary of what was done, what was tested, and what could NOT be tested.

## IMPORTANT: not tested on Windows
I work in a Linux sandbox without Windows, WPF or a display. I could not run the finished program, press Win + .,
or see the window. Everything that is pure logic was tested; everything that touches Windows/WPF was only
compile-checked against stub definitions of the WPF API and reviewed by hand. Please treat the first run on your
PC as the real test and send back anything odd (also the file `%AppData%\EmojiPicker\log.txt`).

## What changed (main ideas)
1. **Picker never takes focus** (like the Windows panel). It is a non-activating window; keys are routed to it by
   the existing keyboard hook while it is open. So the app behind keeps its caret and selection, there is no
   focus juggling, and "arrows after click / after insert / after search" cannot break.
2. **Insert = SendInput Unicode** (no clipboard used). Optional fallback "Paste via clipboard" which restores the
   previous clipboard (all formats it can copy).
3. **Outside click closes, inside click never does**: a low-level mouse hook exists only while the picker is open.
   The mouse wheel over the picker scrolls the picker only. Switching windows (Alt+Tab, taskbar) also closes it.
4. **New grid with its own smooth scrolling** (old one used a ScrollViewer and drew only the rows visible at the
   last render, so rows could stay blank after wheel scrolling). Draggable scrollbar.
5. **Recent**: exact emoji (with skin tone), newest first, atomic save. It does not reorder while you insert from
   the Recent tab, so cells never move under the mouse.
6. **Skin tones fixed in the data**: for 19 emojis with two people (handshake, kiss, couple with heart, people
   holding hands ...) the old code took the first 5 of 25 variants, so tones 2-5 were mixed tones. Now only
   uniform tones are used. Variant names are accurate ("Waving hand: medium skin tone"). If a tone has no
   artwork, the plain emoji is shown and inserted (what you see is what you insert).
7. **Search**: ranked (exact, prefix, word start, keyword, substring), every word must match, emoticons work (":)"),
   "+1" finds thumbs up.
8. **Auto-update actually works now**. Found a real bug: the exe has no target-framework attribute, so .NET used
   old TLS and every HTTPS download silently failed. Now TLS 1.2 is forced. Also the "last checked" time was saved
   even when offline (so an offline start blocked updates for a week); now it is saved only on success.
9. **Brand-new emojis**: Microsoft's Fluent repo has nothing newer than Emoji 15. I baked Twemoji artwork for 8
   Emoji 17 emojis into the app and added a runtime download for any future ones. Still hidden (no artwork
   anywhere yet): cracking face, leftwards/rightwards thumb sign, monarch butterfly, pickle, lighthouse, meteor,
   eraser, net with handle (9 of 1923). They appear automatically once artwork exists.
10. **Memory**: artwork is split into 14 small atlas pages decoded only when needed and released ~12 s after
    the picker closes (plus working-set trim). Pre-rendered once at start-up for a fast first open.
11. Position fixed for display scaling > 100% (old code mixed pixels and DIPs). Opens near the mouse.
12. UI: neutral dark (no pink), info bar with big preview + accurate name for hover and keyboard selection,
    tone button, in-window skin-tone menu (no extra popup windows), Fluent smiley tray icon, proper tray menu.

## Tested (on Linux, with real data)
* Runtime JSON parser output is byte-identical to the embedded `emojis.tsv` (1923 emojis).
* Search ranking, skin-tone names/variants, Recent order/exact variant, key normalisation (unit checks, all pass).
* Atlas: all 3501 mapped cells compared pixel-by-pixel with your old sheet: 0 differences. Coverage:
  1914/1923 emojis, 1587/1660 skin variants have artwork.
* Update pipeline against a local server: download, parse, write cache, reload from cache, weekly skip logic.
* Twemoji file-name rule checked against the real repository (200 OK, including ZWJ sequences).
* Code compiles with C# 5 rules (what Windows' built-in csc supports) against stubs; all sources are pure ASCII.

## NOT tested (needs your PC)
Win + . interception (logic unchanged from your tested version), non-activating window behaviour, SendInput into
your apps, mouse/foreground hooks, the real WPF rendering and animation, tray menu, display scaling, real
download from jsDelivr/unpkg. Known limitations: elevated (admin) apps, games with raw input, mixed-tone couples
are not offered (only uniform tones), 73 skin variants have no artwork.

## Files
`Program.cs` app/tray, `PickerWindow.cs` UI, `Grid.cs` grid, `InputHook.cs` hooks, `Inserter.cs` insert,
`Data.cs` data/search/update, `Art.cs` artwork, `Native.cs` Win32, `art.pak` + `atlas.tsv` artwork,
`emojis.tsv` data, `icon.png` tray icon.

## Update 2
* Backspace with an empty search closes the picker and goes to your app.
* Movable (drag edges/empty areas), resizable (corner grip), glass slider (25-100% solid). Size and glass level are saved. Not tested on Windows.
* Recents: up to 100, saved with temp file + backup (settings.bak), so a crash/power cut cannot lose them.

## Update 3
* No tray icon by default (`showTray=0`), auto-start registered at every launch (`autoStart=1`). `exit-emojipicker.bat` ends the process; `show-tray-icon.bat` brings the icon back. Compile-checked only, not run on Windows.


## Update 4 - Windows panel and picker both opening (hard fix)
Likely cause (not reproducible on Linux): Windows lets a key through if a low-level keyboard hook answers too slowly (~300 ms). The hook ran on the UI thread, which can be busy right after boot or under load, so Win+. reached Windows too.
* Keyboard hook now runs on its own high-priority thread with its own message loop; it never waits for the UI.
* Hook is re-installed after sleep-resume and after unlocking the PC.
* PanelGuard: for 1.5 s after every Win+. press, if a visible window of `TextInputHost.exe` (Windows' emoji panel) appears it is closed/hidden, and the picker keeps inserting into your app. Logged to `%AppData%\EmojiPicker\log.txt` ("Windows emoji panel appeared and was closed"; also "hook latency ... ms" if Windows delivered the key late).
* Optional source-level switch: `disable-windows-emoji-panel.ps1` (admin, then restart).
* Compile-checked only. NOT tested on Windows: the hook thread, the guard hiding the real panel (depends on how your Windows version hosts it).

## Update 5 - Windows panel still opening after restart
* Windows (ctfmon/TextInputHost) can install its keyboard hook after ours and then sees Win+. first. Our hook is now re-installed to the front of the chain 15 s, 30 s and then every 90 s after start (never in the middle of a key combo).
* `StartupApproved` flag is switched back on at every launch (if it was turned off in Task Manager > Startup apps, Windows ignores the Run entry).
* `log.txt` now records: start-up (hook ok, startup entry on/off) and every Win+. the hook receives (with delay in ms).
* `disable-windows-emoji-panel.bat` (new launcher, asks for Administrator) + improved ps1: creates `EnableExpressiveInputShellHotkey=0` if the value did not exist. Restart needed. Not tested on Windows.
