# Pretzel's Lyrics Overlay

Synced lyrics for whatever is playing, floating on your Windows desktop above every window.

## Download

Grab `Pretzel's Lyrics Overlay.exe` from the [Releases](../../releases) page and run it. No install needed.
It uses Microsoft Edge WebView2, which is already on Windows 10 and 11.

## What's in this repo

| Folder | What it is |
| --- | --- |
| `pretzel-overlay/` | The current version (v4): a small C# / .NET Framework 4.8 app with WebView2 |
| `lyrics-overlay/` | The older Electron version (v2.1), kept for reference |

Lyrics come from [LRCLIB](https://lrclib.net). Song details come from the Windows media controls, so it works
with most players: Spotify, SoundCloud in a browser, YouTube and more.

## Build it yourself

**Current version:** `cd pretzel-overlay` then `dotnet build -c Release`

**Electron version:** `cd lyrics-overlay`, then `npm install` and `npm start`

## License

MIT. See [LICENSE](LICENSE). `pretzel-overlay/web/peerjs.min.js` is PeerJS, under its own MIT license.
