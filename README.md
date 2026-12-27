# DTranslate

**Select text in any Windows program, press a shortcut, read the translation right above it.**

DTranslate is a small translator that lives in the system tray. There is no window to switch to and nothing to paste: it works where your text already is, whether that is a browser, a messenger, a document or a borderless game.

**[Download the latest version](https://github.com/diemonic1/DTranslate/releases/latest)** · Windows 10/11, 64-bit · one exe, no installation, no .NET needed

![The translation popup with the dictionary under a selected word](docs/sc1.png)

## Why DTranslate

- **Translate without leaving your program.** The popup opens above the selected text without covering it, and the selection stays in place.
- **Replace text in one keystroke.** Write in your own language, press the shortcut, and the text turns into its translation.
- **Fix the wrong keyboard layout.** `ghbdtn` becomes `привет`, and the system layout switches with it.
- **A dictionary for single words.** Other translations, definitions and usage examples appear under the translation.
- **Your clipboard stays yours.** What you copied earlier is still there after a translation.
- **No accounts or keys.** Google Translate and DeepL both work right away; your own DeepL API key is optional.
- **Ready when you press the shortcut.** Everything is loaded at startup, and recent translations are repeated instantly.

## Shortcuts

| Shortcut | What it does |
|---|---|
| **Ctrl+Space** | Show the translation of the selected text |
| **Ctrl+Alt+Space** | Replace the selected text with its translation |
| **Ctrl+Q** | Fix the keyboard layout of the selected text |

All of them can be changed in the settings.

The direction is chosen for you: text is translated into your main language, and text already in that language goes into the second one. By default these are Russian and English; pick your own in the settings.

## Features

### Translation popup

- **Pin** the popup to keep it on top of other windows and move it around.
- **Change the languages** by clicking them in the header, for this translation only.
- **Switch between Google and DeepL** and see how quickly each one responds.
- **Select part of the translation** and copy it with Ctrl+C, or use the buttons to copy it all or put it in place of the original.
- **Works over games** in borderless mode. Windows does not allow any window over a game in exclusive full screen.

### Dictionary

Select one word to see more than a translation. Choose the source you prefer:

- **Google Dictionary**: translations by part of speech with reverse translations, definitions and examples.
- **Reverso Context**: translations and examples from real texts.
- **Wiktionary**: definitions in English for words of any language.

### Make it yours

- Light, dark or system theme, background opacity, any installed font, loading bar color.
- The popup above the text or near the cursor.
- An interface in 15 languages: English, Chinese, Hindi, Spanish, French, Arabic, Bengali, Portuguese, Russian, Urdu, Indonesian, German, Japanese, Turkish and Korean.
- A hidden tray icon, if you want the program to be completely out of sight.

### Automatic updates

At startup DTranslate checks for a new version and offers to install it. **Install** downloads the update and restarts the program; **Later** leaves it until the next start. You can turn this off or check for updates yourself in the settings.

## Getting started

1. Download the zip from the [latest release](https://github.com/diemonic1/DTranslate/releases/latest) and unpack `DTranslate.exe` into any folder.
2. Start it. The settings open the first time; after that the program stays in the tray.
3. Select some text and press **Ctrl+Space**.

To open the settings later, click the tray icon or start `DTranslate.exe` again.

## Privacy

The selected text is sent only to the translation and dictionary services you use. DTranslate has no server, no accounts and no analytics. It contacts GitHub only to check for updates and download them. The diagnostic log is off by default and never contains the text you translate.

## For developers

DTranslate is written in C# with WPF on .NET 9. Building, publishing a release and other technical details are described in [docs/BUILDING.md](docs/BUILDING.md).
