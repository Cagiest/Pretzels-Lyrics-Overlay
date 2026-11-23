// The settings window. Every control is built from SECTIONS; a change goes straight to the overlays
// (window.lyricsOverlay, from preload-settings.js) and the window redraws from what the app sends back.

const api = window.lyricsOverlay;

const SECTIONS = [
    { title: 'Overlays', rows: [
        { type: 'switch', label: 'Show lyrics', key: 'hidden', invert: true },
        { type: 'switch', label: 'Show now playing', key: 'infoHidden', invert: true },
        { type: 'switch', label: 'Lock in place (clicks pass through)', key: 'locked' },
        { type: 'button', label: 'Positions and sizes', text: 'Reset', action: 'resetPositions' }
    ] },
    { title: 'Lyrics', rows: [
        { type: 'range', label: 'Text size', key: 'fontSize', min: 16, max: 96, unit: ' px' },
        { type: 'seg', label: 'Weight', key: 'weight', options: [[500, 'Medium'], [600, 'Semibold'], [700, 'Bold']] },
        { type: 'seg', label: 'Alignment', key: 'align', options: [['left', 'Left'], ['center', 'Centre'], ['right', 'Right']] },
        { type: 'seg', label: 'Lines shown', key: 'lines', options: [[0, 'Fit'], [1, '1'], [3, '3'], [5, '5']] },
        { type: 'seg', label: 'Backdrop', key: 'backdrop', options: [['none', 'None'], ['shadow', 'Shadow'], ['panel', 'Panel']] },
        { type: 'switch', label: 'Duet sides (second singer on the other side)', key: 'duetSides' },
        { type: 'range', label: 'Glow', key: 'glow', min: 0, max: 100, unit: '%' },
        { type: 'seg', label: 'Bounce', key: 'lyricMotion', options: [['letter', 'Letter by letter'], ['word', 'Word by word']] },
        { type: 'range', label: 'Letter bounce height', key: 'letterBounce', min: 0, max: 200, unit: '%', show: s => s.lyricMotion !== 'word' },
        { type: 'range', label: 'Letter bounce length', key: 'letterLength', min: 40, max: 300, unit: '%', show: s => s.lyricMotion !== 'word' },
        { type: 'range', label: 'Word bounce height', key: 'wordBounce', min: 0, max: 200, unit: '%', show: s => s.lyricMotion === 'word' },
        { type: 'range', label: 'Word bounce length', key: 'wordLength', min: 40, max: 300, unit: '%', show: s => s.lyricMotion === 'word' },
        { type: 'range', label: 'Aura (cover colours)', key: 'aura', min: 0, max: 150, unit: '%', scale: 100 }
    ] },
    { title: 'Spicy Lyrics', rows: [
        { type: 'secret', label: 'Key', key: 'spicyKey', placeholder: 'Your Spicy Lyrics key' },
        { type: 'note', id: 'spicyStatus',
          text: 'Optional: word-by-word lyrics with backing vocals. Make a key at developers.spicylyrics.org and add https://app.pretzel as an allowed website for it. Your key stays on this PC.' }
    ] },
    { title: 'Spotify account', rows: [
        { type: 'spotify', label: 'Account' },
        { type: 'note', id: 'spotifyStatus',
          text: "Optional: sign in and the overlay asks Spotify exactly which track you're playing (on any device), so Spicy Lyrics works for every song. Windows only tells it the name. You sign in on Spotify's own page, in a window of the app's; it stays on this PC." }
    ] },
    { title: 'Now playing', rows: [
        { type: 'switch', label: 'Cover', key: 'showCover' },
        { type: 'switch', label: 'Title', key: 'showTitle' },
        { type: 'switch', label: 'Artist', key: 'showArtist' },
        { type: 'range', label: 'Cover size', key: 'coverSize', min: 24, max: 120, unit: ' px' }
    ] },
    { title: 'General', rows: [
        { type: 'switch', label: 'Fade out while the mouse is over them (when locked)', key: 'fadeOnHover' },
        { type: 'switch', label: 'Start with Windows', key: 'startWithWindows' },
        { type: 'button', label: 'Settings and positions are saved in your AppData folder', text: 'Open folder', action: 'openFolder' }
    ] }
];

let settings = {};
let spotify = {};
const updaters = [];
const notes = {};

const el = (tag, cls, text) => {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text !== undefined) e.textContent = text;
    return e;
};

const build = () => {
    const root = document.getElementById('sections');
    SECTIONS.forEach((section) => {
        root.appendChild(el('h2', '', section.title));
        const card = el('div', 'card');
        section.rows.forEach((row) => {
            const line = el('div', 'row');
            line.appendChild(el('span', 'label', row.label));
            if (row.type === 'switch') {
                const sw = el('button', 'switch');
                sw.type = 'button';
                sw.setAttribute('role', 'switch');
                sw.setAttribute('aria-label', row.label);
                const on = () => (row.invert ? !settings[row.key] : !!settings[row.key]);
                sw.addEventListener('click', () => api.set({ [row.key]: row.invert ? on() : !on() }));
                updaters.push(() => { sw.classList.toggle('on', on()); sw.setAttribute('aria-checked', String(on())); });
                line.appendChild(sw);
            } else if (row.type === 'seg') {
                const seg = el('div', 'seg');
                const buttons = row.options.map(([value, text]) => {
                    const b = el('button', '', text);
                    b.type = 'button';
                    b.addEventListener('click', () => api.set({ [row.key]: value }));
                    seg.appendChild(b);
                    return [value, b];
                });
                updaters.push(() => buttons.forEach(([value, b]) => b.classList.toggle('on', settings[row.key] === value)));
                line.appendChild(seg);
            } else if (row.type === 'range') {
                const scale = row.scale || 1;
                const value = el('span', 'value');
                const input = el('input');
                input.type = 'range';
                input.min = row.min;
                input.max = row.max;
                input.step = 1;
                const paint = () => {
                    input.style.setProperty('--fill', `${((input.value - row.min) / (row.max - row.min)) * 100}%`);
                    value.textContent = row.format ? row.format(Number(input.value)) : `${input.value}${row.unit}`;
                };
                input.addEventListener('input', () => { paint(); api.set({ [row.key]: Number(input.value) / scale }); });
                updaters.push(() => {
                    if (document.activeElement === input) return; // don't fight the slider being dragged
                    input.value = Math.round((settings[row.key] || 0) * scale);
                    paint();
                });
                line.appendChild(input);
                line.appendChild(value);
            } else if (row.type === 'secret') {
                const input = el('input', 'secret');
                input.type = 'password';
                input.placeholder = row.placeholder || '';
                input.spellcheck = false;
                input.autocomplete = 'off';
                let timer = null;
                input.addEventListener('input', () => {
                    clearTimeout(timer);
                    timer = setTimeout(() => api.set({ [row.key]: input.value.trim() }), 500);
                });
                input.addEventListener('focus', () => { input.type = 'text'; });
                input.addEventListener('blur', () => { input.type = 'password'; });
                updaters.push(() => { if (document.activeElement !== input) input.value = settings[row.key] || ''; });
                line.appendChild(input);
            } else if (row.type === 'note') {
                line.classList.add('note');
                line.textContent = '';
                const status = el('div', 'status');
                const help = el('div', 'help', row.text);
                line.appendChild(status);
                line.appendChild(help);
                notes[row.id] = status;
            } else if (row.type === 'spotify') {
                // signed in to Spotify or not (SpotifyWindow.cs)
                const b = el('button', 'button', 'Sign in');
                b.type = 'button';
                b.addEventListener('click', () => api.action(spotify.signedIn ? 'spotifySignOut' : 'spotifySignIn'));
                line.appendChild(b);
                updaters.push(() => {
                    b.textContent = spotify.signedIn ? 'Sign out' : 'Sign in';
                });
            } else if (row.type === 'button') {
                const b = el('button', 'button', row.text);
                b.type = 'button';
                b.addEventListener('click', () => api.action(row.action));
                line.appendChild(b);
            }
            if (row.stack) line.classList.add('stack'); // the choices on their own line under the label
            if (row.show) updaters.push(() => { line.hidden = !row.show(settings); }); // rows for one choice only
            card.appendChild(line);
        });
        root.appendChild(card);
    });
};

const showSong = (song, source) => {
    const title = document.getElementById('songTitle');
    const artist = document.getElementById('songArtist');
    const from = document.getElementById('songSource');
    const cover = document.getElementById('cover');
    const playing = !!(song && song.title);
    document.body.classList.toggle('waiting', !playing);
    if (playing) {
        title.textContent = song.title;
        artist.textContent = song.artist || '';
        const ok = song.cover && (/^https:\/\/[^/]+\.sndcdn\.com\//.test(song.cover) || /^data:image\//.test(song.cover));
        if (ok) { if (cover.getAttribute('src') !== song.cover) cover.src = song.cover; } else cover.removeAttribute('src');
        from.textContent = source ? `${source.player}${source.via ? ` · ${source.via}` : ''}` : '';
        return;
    }
    title.textContent = 'Nothing playing';
    artist.textContent = 'Play music in any app (Spotify, a browser, Apple Music, ...) and its lyrics show up.';
    from.textContent = '';
    const link = el('a', '', 'Word-by-word lyrics for SoundCloud');
    link.addEventListener('click', () => api.action('openUserscript'));
    from.appendChild(link);
};

const render = (data) => {
    settings = data.settings;
    spotify = data.spotify || {};
    updaters.forEach(fn => fn());
    showSong(data.song, data.source);
    if (notes.spicyStatus) notes.spicyStatus.textContent = data.spicyStatus || '';
    if (notes.spotifyStatus) notes.spotifyStatus.textContent = spotify.status || '';
    document.getElementById('version').textContent = `Version ${data.version}`;
};

build();
document.getElementById('quit').addEventListener('click', () => api.action('quit'));
api.onUpdate(render);
api.get().then(render);
