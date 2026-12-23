# EmojiPicker

*Author: Rohan Kumar*

A lightweight replacement for the Windows emoji panel: dark, semi-transparent, Microsoft Fluent emojis,
instant search, arrow keys that always work, and the picker never steals focus from the app you type in.

## Run (2 steps)

1. Extract the zip and open the `EmojiPicker` folder.
2. Double-click **`build.bat`**. It compiles `EmojiPicker.exe` with the C# compiler that ships with Windows
   (nothing to install) and starts it in the system tray.

Afterwards just double-click `EmojiPicker.exe` (or use **Start with Windows** in the tray menu).
If the build fails, copy the error text from the window and send it back.

## Using it

| Key | Action |
|---|---|
| **Win + .** (or Win + ;) | open / close the picker anywhere |
| type | search (Backspace erases; Ctrl+Backspace or Delete clears) |
| Backspace with empty search | closes the picker and deletes in your app (to fix an emoji you just inserted) |
| Arrow keys / PgUp / PgDn / Home / End | move the selection, also right after searching |
| **Enter** or click | insert the emoji, the picker **stays open** |
| Shift+Enter or right-click | choose a skin tone for that one emoji |
| Ctrl+Up / Ctrl+Down | change the default skin tone (also the hand button in the search bar) |
| Tab / Shift+Tab, Ctrl+1 ... Ctrl+0 | switch category |
| drag the window edge / empty area | move the window |
| drag the corner grip (bottom-right) | resize (emoji columns adjust); size is remembered |
| slider in the bottom bar | glass: make the window more transparent (remembered) |
| **Esc**, Win + . again, or a click outside | close |

**Runs silently:** there is no tray icon by default, and it registers itself to start with Windows at every launch, so after a restart `Win + .` always opens this picker and never the Windows panel. Keep the folder where it is (do not move/delete it).

* Windows panel still opens? The picker closes it by itself, re-takes the front of the keyboard-hook chain every 90 s, and logs to `%AppData%\EmojiPicker\log.txt`. For the hard fix at the source: double-click `disable-windows-emoji-panel.bat` (asks for Administrator), then restart the PC.
* Stop it completely: double-click `exit-emojipicker.bat`.
* Want the tray icon back: double-click `show-tray-icon.bat` (tray menu then has *Hide this tray icon*, Exit, options).
* Double-clicking `EmojiPicker.exe` again just opens the picker.

Tray icon (when shown): open picker, check for new emojis, insert method, start with Windows, open data folder, **Exit**
(Exit ends the process completely).

## Data and updates

* Emoji list/names/keywords: emojibase 18 (Unicode 17), embedded. Re-checked from the CDN at start-up and every
  6 h while running; a real download happens at most weekly (or use **Check for new emojis now**).
* Artwork: Microsoft Fluent emojis (MIT), embedded. Microsoft has not published Fluent art for the newest
  emojis, so for emojis that are brand new in the data the app downloads Twemoji artwork (CC-BY 4.0, jdecked
  fork) into `%AppData%\EmojiPicker\art`. Turn this off in the tray menu to hide such emojis instead.
* Your recents and settings: `%AppData%\EmojiPicker\settings.txt`. Problems are logged to `log.txt` there.

## Notes

* Apps running **as administrator** ignore keyboard hooks and injected text from a normal program. To use the
  picker there, run `EmojiPicker.exe` as administrator too.
* If an app does not accept the typed emoji, switch **Insert method** to *Paste via clipboard* in the tray menu.
* `disable-windows-emoji-panel.ps1` / `enable-...ps1` are optional and not normally needed.
