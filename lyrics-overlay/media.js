// What's playing in any app, from Windows' media controls, read by media-helper.exe (a small C# program built
// with the compiler that comes with Windows: see media-helper/). Calls onState(state) about every 250 ms and
// onCover(dataUrl, key) when the picture changes; state is null while nothing is playing anywhere. Restarts the
// helper if it ever stops.
//   state: { app, title, artist, album, playing, pos, at, dur }

const { spawn } = require('child_process');
const path = require('path');
const readline = require('readline');

// inside the built app the helper is kept outside the packed archive (asarUnpack), where Windows can run it
const helperPath = () => path.join(__dirname, 'media-helper', 'media-helper.exe').replace(/app\.asar([\\/])/, 'app.asar.unpacked$1');

module.exports = function watchMedia({ onState, onCover }) {
    let child = null;
    let stopped = false;
    let restartDelay = 1000;

    const start = () => {
        if (stopped) return;
        child = spawn(helperPath(), [], { windowsHide: true });
        readline.createInterface({ input: child.stdout }).on('line', (line) => {
            let msg;
            try { msg = JSON.parse(line); } catch (e) { return; }
            restartDelay = 1000;
            if (msg.type === 'state') onState(msg);
            else if (msg.type === 'none') onState(null);
            else if (msg.type === 'cover' && typeof msg.data === 'string') onCover(msg.data, msg.key);
        });
        child.stderr.resume();
        let ended = false;
        const again = () => {
            if (ended) return; // 'error' and 'exit' can both come
            ended = true;
            child = null;
            onState(null);
            if (stopped) return;
            setTimeout(start, restartDelay);
            restartDelay = Math.min(restartDelay * 2, 30000);
        };
        child.on('error', again);
        child.on('exit', again);
    };
    start();

    return {
        stop() { stopped = true; if (child) child.kill(); }
    };
};

// a readable name for the app a song is playing in, from Windows' id for it
module.exports.appName = (id) => {
    const s = String(id || '');
    const known = [
        [/spotify/i, 'Spotify'], [/opera.*gx/i, 'Opera GX'], [/opera/i, 'Opera'], [/chrome/i, 'Chrome'],
        [/msedge|microsoftedge/i, 'Edge'], [/firefox|mozilla/i, 'Firefox'], [/brave/i, 'Brave'], [/vivaldi/i, 'Vivaldi'],
        [/applemusic|apple\.music|itunes/i, 'Apple Music'], [/zunemusic|media\s*player/i, 'Media Player'],
        [/vlc/i, 'VLC'], [/foobar/i, 'foobar2000'], [/tidal/i, 'TIDAL'], [/deezer/i, 'Deezer'], [/amazon/i, 'Amazon Music'],
        [/youtube/i, 'YouTube Music'], [/soundcloud/i, 'SoundCloud'], [/discord/i, 'Discord']
    ];
    const hit = known.find(([re]) => re.test(s));
    if (hit) return hit[1];
    return s.replace(/\.exe$/i, '').split(/[\\.!]/).filter(Boolean).pop() || 'a player';
};
