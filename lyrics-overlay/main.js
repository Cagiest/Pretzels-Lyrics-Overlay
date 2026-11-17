// Pretzel's Lyrics Overlay: synced lyrics floating on the desktop, above every window, for whatever is playing.
//
// Where the song comes from:
//   - any player (Spotify, a browser, Apple Music, ...): Windows' media controls tell what's playing and where
//     (media.js, media-helper/), and the lyrics are looked up on LRCLIB (lyrics.js), cover colours from the cover (palette.js).
//   - SoundCloud with the LiquidCloud userscript: the userscript posts its own lyrics (Spicy Lyrics, word timing,
//     its timing offsets) and position to http://127.0.0.1:8766/state; while it's sending, it wins.
// The overlays themselves are in core.js. This adds the tray icon, the settings window, the sources, the local
// server, the shortcuts and starting with Windows. All settings live here (the settings window).
//
// Built into one file, "Pretzel's Lyrics Overlay.exe" (npm run dist): nothing to install, it lives in the tray.

const { app, Tray, Menu, BrowserWindow, globalShortcut, nativeImage, nativeTheme, dialog, ipcMain, shell } = require('electron');
const fs = require('fs');
const http = require('http');
const path = require('path');
const createOverlay = require('./core');
const watchMedia = require('./media');
const findLyrics = require('./lyrics');
const paletteFrom = require('./palette');

const NAME = "Pretzel's Lyrics Overlay";
// LYRICS_OVERLAY_TEST=1 runs a second copy beside the real one (own settings, port 8767), for trying changes
const TEST = process.env.LYRICS_OVERLAY_TEST === '1';
const PORT = TEST ? 8767 : 8766;
const USERSCRIPT_PAGE = 'https://github.com/Cagiest/LiquidCloud';

app.setName(NAME);
app.setPath('userData', path.join(app.getPath('appData'), TEST ? `${NAME} (test)` : NAME));
// settings from before the rename ("Lyrics Overlay") come along once
try {
    const old = path.join(app.getPath('appData'), 'Lyrics Overlay', 'settings.json');
    const now = path.join(app.getPath('userData'), 'settings.json');
    if (!TEST && !fs.existsSync(now) && fs.existsSync(old)) {
        fs.mkdirSync(path.dirname(now), { recursive: true });
        fs.copyFileSync(old, now);
    }
} catch (e) {}

if (!app.requestSingleInstanceLock()) app.quit();

app.setAppUserModelId('com.pretzel.lyricsoverlay');
nativeTheme.themeSource = 'dark';

let tray = null;
let overlay = null;
let settingsWin = null;

const icon = nativeImage.createFromPath(path.join(__dirname, 'assets', 'icon.png'));

// the .exe to start with Windows: the single-file build unpacks itself to a temporary folder each time, so
// it is the original file that has to be remembered, not the running copy
const exePath = () => process.env.PORTABLE_EXECUTABLE_FILE || process.execPath;
const applyLogin = () => {
    if (!app.isPackaged) return; // a development copy would register electron.exe
    app.setLoginItemSettings({ openAtLogin: overlay.settings().startWithWindows, path: exePath(), args: [] });
};

/* ---------- Sources ---------- */
// The userscript wins while it is sending and either it is playing or nothing else is.
const fromScript = { at: 0, playing: false, ver: null, lyrics: null };
const fromSystem = { state: null, key: '', n: 0, ver: '', lyrics: null, sentVer: '', cover: '', palette: [], app: '' };
let current = '';            // 'script' | 'system' | ''

const scriptFresh = () => Date.now() - fromScript.at < 2500;
const pick = () => {
    if (scriptFresh() && (fromScript.playing || !(fromSystem.state && fromSystem.state.playing))) return 'script';
    return fromSystem.state && fromSystem.state.title ? 'system' : '';
};

// what the userscript posts to /state: { ver, at, title, artist, pos, playing, palette, cover, lyrics? }
const takeScriptState = (st) => {
    if (!st || typeof st !== 'object') return { ver: fromScript.ver };
    fromScript.at = Date.now();
    fromScript.playing = !!st.playing;
    if (st.lyrics) { fromScript.ver = st.ver; fromScript.lyrics = st.lyrics; }
    if (pick() === 'script') {
        const out = { ...st };
        if (current !== 'script' && !out.lyrics) out.lyrics = fromScript.lyrics; // switching back: the lyrics it sent before
        current = 'script';
        overlay.handleState(out);
    }
    return { ver: fromScript.ver };
};

const sendSystem = () => {
    const s = fromSystem.state;
    if (pick() !== 'system') {
        // nothing playing anywhere (and no userscript): clear what's shown, once
        if (current === 'system' && !s) { current = ''; overlay.handleState({ ver: 'none', at: Date.now(), lyrics: { message: '' } }); }
        return;
    }
    const at = s.at > 1e12 && s.at <= Date.now() + 1000 ? s.at : Date.now();
    const out = {
        ver: fromSystem.ver,
        at,
        title: s.title,
        artist: s.artist,
        pos: (Number(s.pos) || 0) - (overlay.settings().offset || 0), // + = lyrics later
        playing: !!s.playing,
        palette: fromSystem.palette,
        cover: fromSystem.cover
    };
    if (current !== 'system' || fromSystem.sentVer !== fromSystem.ver) {
        out.lyrics = fromSystem.lyrics || { message: '' };
        fromSystem.sentVer = fromSystem.ver;
    }
    current = 'system';
    overlay.handleState(out);
};

const takeSystemState = (s) => {
    fromSystem.state = s && s.title ? s : null;
    if (fromSystem.state) {
        const key = `${s.app}|${s.title}|${s.artist}`;
        if (key !== fromSystem.key) {
            // a new song: look up its lyrics, and forget the last song's cover
            fromSystem.key = key;
            fromSystem.app = s.app;
            fromSystem.cover = '';
            fromSystem.palette = [];
            fromSystem.ver = `sys:${++fromSystem.n}`;
            fromSystem.lyrics = { message: 'Looking for lyrics…' };
            const asked = key;
            findLyrics({ title: s.title, artist: s.artist, dur: s.dur }).then((found) => {
                if (fromSystem.key !== asked) return;
                fromSystem.ver = `sys:${++fromSystem.n}`;
                fromSystem.lyrics = found;
                sendSystem();
                onChange();
            });
            onChange();
        }
    }
    sendSystem();
};

const takeSystemCover = (dataUrl, key) => {
    if (key && key !== fromSystem.key) return; // a late picture of the previous song
    fromSystem.cover = dataUrl;
    try { fromSystem.palette = paletteFrom(dataUrl); } catch (e) { fromSystem.palette = []; }
    sendSystem();
    onChange();
};

// for the settings window and tray: where the song is coming from
const sourceInfo = () => {
    if (current === 'script' && scriptFresh()) return { player: 'SoundCloud', via: 'LiquidCloud userscript' };
    if (current === 'system' && fromSystem.state) {
        const lyr = fromSystem.lyrics || {};
        return { player: watchMedia.appName(fromSystem.app), via: lyr.synced ? lyr.credit : (lyr.message || '') };
    }
    return null;
};

/* ---------- Settings window ---------- */
const settingsData = () => ({ settings: overlay.settings(), song: overlay.song(), source: sourceInfo(), version: app.getVersion() });

const pushSettings = () => {
    if (settingsWin && !settingsWin.isDestroyed()) settingsWin.webContents.send('settings:update', settingsData());
};

const openSettings = () => {
    if (settingsWin && !settingsWin.isDestroyed()) {
        if (settingsWin.isMinimized()) settingsWin.restore();
        settingsWin.show();
        settingsWin.focus();
        return;
    }
    settingsWin = new BrowserWindow({
        width: 460,
        height: 900,
        minWidth: 420,
        minHeight: 420,
        title: NAME,
        icon,
        show: false,
        autoHideMenuBar: true,
        backgroundColor: '#00000000',
        backgroundMaterial: 'mica', // Windows 11; Windows 10 shows plain dark
        maximizable: false,
        fullscreenable: false,
        webPreferences: {
            preload: path.join(__dirname, 'preload-settings.js'),
            contextIsolation: true,
            nodeIntegration: false
        }
    });
    settingsWin.setMenu(null);
    settingsWin.loadFile(path.join(__dirname, 'settings.html'));
    settingsWin.once('ready-to-show', () => settingsWin.show());
    settingsWin.webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
    settingsWin.webContents.on('will-navigate', (e) => e.preventDefault());
    settingsWin.on('closed', () => { settingsWin = null; });
};

const fromSettings = (e) => settingsWin && !settingsWin.isDestroyed() && e.sender === settingsWin.webContents;

ipcMain.handle('settings:get', (e) => (fromSettings(e) ? settingsData() : null));

ipcMain.on('settings:set', (e, patch) => {
    if (!fromSettings(e) || !patch || typeof patch !== 'object') return;
    const { startWithWindows, ...rest } = patch;
    if (typeof startWithWindows === 'boolean') overlay.set('startWithWindows', startWithWindows, applyLogin);
    if (Object.keys(rest).length) overlay.handleSettings(rest); // only known keys with valid values (core.js)
    if ('offset' in rest) sendSystem();
});

ipcMain.on('settings:action', (e, name) => {
    if (!fromSettings(e)) return;
    if (name === 'resetPositions') overlay.resetPositions();
    if (name === 'openUserscript') shell.openExternal(USERSCRIPT_PAGE);
    if (name === 'quit') app.quit();
});

/* ---------- Tray ---------- */
const buildMenu = () => {
    if (!tray || !overlay) return;
    const playing = overlay.nowPlaying();
    const settings = overlay.settings();
    const source = sourceInfo();
    tray.setContextMenu(Menu.buildFromTemplate([
        { label: playing ? `${playing.slice(0, 60)}${source ? ` (${source.player})` : ''}` : 'Nothing playing', enabled: false },
        { type: 'separator' },
        { label: 'Settings…', click: openSettings },
        { label: 'Lock in place (clicks pass through)', type: 'checkbox', checked: settings.locked, accelerator: 'Ctrl+Alt+L', click: overlay.toggleLock },
        { label: 'Hide both', type: 'checkbox', checked: settings.hidden && settings.infoHidden, accelerator: 'Ctrl+Alt+H', click: overlay.toggleHidden },
        { type: 'separator' },
        { label: 'Quit', click: () => app.quit() }
    ]));
    tray.setToolTip(playing ? `${NAME} — ${playing.slice(0, 80)}` : NAME);
};

let changeTimer = null;
const onChange = () => {
    // songs, sources and settings can change several times in a moment: redraw the menu and window once
    clearTimeout(changeTimer);
    changeTimer = setTimeout(() => { buildMenu(); pushSettings(); }, 50);
};

/* ---------- Receiving the song from the LiquidCloud userscript ---------- */
const server = http.createServer((req, res) => {
    // only the userscript's JSON posts: a web page cannot send this content type here without a CORS
    // preflight, which is never answered
    if (req.method !== 'POST' || req.url !== '/state' || !/application\/json/.test(req.headers['content-type'] || '')) {
        res.writeHead(404);
        res.end();
        return;
    }
    let body = '';
    req.setEncoding('utf8');
    req.on('data', (chunk) => {
        body += chunk;
        if (body.length > 4e6) req.destroy();
    });
    req.on('end', () => {
        let data;
        try { data = JSON.parse(body); } catch (e) { res.writeHead(400); res.end(); return; }
        const reply = takeScriptState(data);
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify(reply));
    });
});
server.on('error', (e) => {
    // without the port the userscript can't reach us, but every other player still works
    if (e.code !== 'EADDRINUSE') dialog.showErrorBox(NAME, String(e.message || e));
});

/* ---------- Start ---------- */
// starting it again (double-clicking the .exe while it runs): bring the overlays back and open the settings
app.on('second-instance', () => {
    if (!overlay) return;
    overlay.bringBack();
    openSettings();
});

let media = null;

app.whenReady().then(() => {
    const settingsFile = path.join(app.getPath('userData'), 'settings.json');
    const firstRun = !fs.existsSync(settingsFile);
    overlay = createOverlay({ settingsFile, onChange });
    tray = new Tray(icon.resize({ width: 32, height: 32 }));
    tray.on('click', openSettings);
    overlay.start();
    buildMenu();
    applyLogin();
    globalShortcut.register('Ctrl+Alt+L', overlay.toggleLock);
    globalShortcut.register('Ctrl+Alt+H', overlay.toggleHidden);
    server.listen(PORT, '127.0.0.1');
    media = watchMedia({ onState: takeSystemState, onCover: takeSystemCover });
    // the userscript going quiet hands the overlay back to the other players
    setInterval(() => { if (current === 'script' && !scriptFresh()) { current = ''; sendSystem(); onChange(); } }, 1000);
    if (firstRun) openSettings(); // the first time, show where everything is
});

app.on('will-quit', () => {
    globalShortcut.unregisterAll();
    if (media) media.stop();
    if (overlay) overlay.flush();
});

// the overlays never close on their own (closing one hides it), so only the settings window can be the last
// window to close: the app stays in the tray
app.on('window-all-closed', () => {});
