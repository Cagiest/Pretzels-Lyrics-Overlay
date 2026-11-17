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
        { type: 'range', label: 'Glow', key: 'glow', min: 0, max: 100, unit: '%' },
        { type: 'range', label: 'Aura (cover colours)', key: 'aura', min: 0, max: 150, unit: '%', scale: 100 },
        { type: 'range', label: 'Timing (other players)', key: 'offset', min: -30, max: 30, scale: 10,
          format: v => (v === 0 ? 'On time' : `${(Math.abs(v) / 10).toFixed(1)} s ${v > 0 ? 'later' : 'earlier'}`) }
    ] },
    { title: 'Now playing', rows: [
        { type: 'switch', label: 'Cover', key: 'showCover' },
        { type: 'switch', label: 'Title', key: 'showTitle' },
        { type: 'switch', label: 'Artist', key: 'showArtist' },
        { type: 'range', label: 'Cover size', key: 'coverSize', min: 24, max: 120, unit: ' px' }
    ] },
    { title: 'General', rows: [
        { type: 'switch', label: 'Fade out while the mouse is over them (when locked)', key: 'fadeOnHover' },
        { type: 'switch', label: 'Start with Windows', key: 'startWithWindows' }
    ] }
];

let settings = {};
const updaters = [];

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
            } else if (row.type === 'button') {
                const b = el('button', 'button', row.text);
                b.type = 'button';
                b.addEventListener('click', () => api.action(row.action));
                line.appendChild(b);
            }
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
    updaters.forEach(fn => fn());
    showSong(data.song, data.source);
    document.getElementById('version').textContent = `Version ${data.version}`;
};

build();
document.getElementById('quit').addEventListener('click', () => api.action('quit'));
api.onUpdate(render);
api.get().then(render);
