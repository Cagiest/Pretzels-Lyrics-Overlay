// Finds synced lyrics for a song from any player, on LRCLIB (lrclib.net: free, open, no key). Lines come
// with times; words get estimated times (the same estimate the LiquidCloud userscript uses for LRCLIB), so
// they light up one by one. Returns { synced, lines, credit } in the overlay's format, or { message }.
// (On SoundCloud with the LiquidCloud userscript, the userscript sends better ones: Spicy Lyrics, word timing.)

const AGENT = "Pretzel's Lyrics Overlay (https://github.com/Cagiest/LiquidCloud)";

// "Artist - Title (Official Video) [4K]" and similar, as video sites and SoundCloud uploads name songs
const cleanTitle = (title) => String(title || '')
    .replace(/\s*[([](?:official|lyric|lyrics|audio|video|music video|visuali[sz]er|hd|hq|4k|explicit|clean|out now|free download|prod\.?[^)\]]*|remaster(?:ed)?[^)\]]*)[^)\]]*[)\]]/gi, '')
    .replace(/\s*-\s*(?:remaster(?:ed)?(?:\s+\d{4})?|\d{4}\s+remaster(?:ed)?|single version|radio edit)\s*$/i, '')
    .replace(/\s+/g, ' ')
    .trim();

const cleanArtist = (artist) => String(artist || '')
    .replace(/\s*-\s*topic$/i, '')       // YouTube's auto-generated channels
    .replace(/\s*(?:vevo|official)$/i, '')
    .trim();

// the names to try: as given, then "Artist - Title" split out of the title (video sites put both there)
const candidates = ({ title, artist }) => {
    const list = [{ title: cleanTitle(title), artist: cleanArtist(artist) }];
    const dash = cleanTitle(title).split(/\s+[-–—]\s+/);
    if (dash.length === 2) list.push({ title: dash[1], artist: dash[0] });
    // "feat." parts are often missing on LRCLIB
    list.slice().forEach(c => {
        const t = c.title.replace(/\s*[([]?(?:feat|ft|with)\.?\s[^)\]]*[)\]]?/i, '').trim();
        if (t && t !== c.title) list.push({ title: t, artist: c.artist });
    });
    return list.filter(c => c.title && c.artist);
};

const ask = async (url) => {
    const res = await fetch(url, { headers: { 'User-Agent': AGENT } });
    if (res.status === 404) return null;
    if (!res.ok) throw new Error(`LRCLIB answered ${res.status}`);
    return res.json();
};

const plain = (s) => String(s || '').toLowerCase().normalize('NFKD').replace(/[^\p{L}\p{N}]/gu, '');

const parseLrc = (text) => {
    const lines = [];
    String(text || '').split(/\r?\n/).forEach((row) => {
        const stamps = [...row.matchAll(/\[(\d+):(\d+(?:\.\d+)?)\]/g)];
        if (!stamps.length) return;
        const words = row.replace(/\[[^\]]*\]/g, '').trim();
        stamps.forEach(m => lines.push({ t: Number(m[1]) * 60 + Number(m[2]), text: words }));
    });
    return lines.sort((a, b) => a.t - b.t);
};

// word times spread over the line by length (as the userscript's addEstimatedWords)
const addWords = (lines) => {
    lines.forEach((line, i) => {
        const next = lines[i + 1];
        line.end = next ? Math.max(next.t, line.t + 0.2) : line.t + 8;
        const parts = line.text.split(/\s+/).filter(Boolean);
        if (!parts.length) return;
        const span = Math.min(next ? Math.max(0.4, next.t - line.t) : 4, Math.max(1.2, parts.length * 0.55));
        const total = parts.reduce((sum, w) => sum + w.length + 1, 0);
        let at = line.t;
        line.words = parts.map((text) => {
            const len = span * (text.length + 1) / total;
            const word = { t: at, e: at + len, text, glue: false };
            at += len;
            return word;
        });
    });
    return lines;
};

const cache = new Map();

module.exports = async function findLyrics(song) {
    const key = `${song.artist}|${song.title}|${Math.round(song.dur || 0)}`;
    if (cache.has(key)) return cache.get(key);
    let result = { message: 'No synced lyrics found for this song' };
    try {
        for (const c of candidates(song)) {
            const q = new URLSearchParams({ track_name: c.title, artist_name: c.artist });
            if (song.dur > 0) q.set('duration', String(Math.round(song.dur)));
            let hit = await ask(`https://lrclib.net/api/get?${q}`);
            if (!hit || !hit.syncedLyrics) {
                // a looser search: same title, the artist named somewhere, length within 4 s
                const found = await ask(`https://lrclib.net/api/search?${new URLSearchParams({ track_name: c.title, artist_name: c.artist })}`) || [];
                hit = found.find(r => r.syncedLyrics && plain(r.trackName) === plain(c.title)
                    && (plain(r.artistName).includes(plain(c.artist)) || plain(c.artist).includes(plain(r.artistName)))
                    && (!(song.dur > 0) || !r.duration || Math.abs(r.duration - song.dur) <= 4));
            }
            if (hit && hit.syncedLyrics) {
                const lines = addWords(parseLrc(hit.syncedLyrics));
                if (lines.length) { result = { synced: true, lines, credit: 'Lyrics from LRCLIB' }; break; }
            }
            if (hit && hit.instrumental) { result = { message: 'Instrumental' }; break; }
        }
    } catch (e) {
        return { message: "Couldn't reach LRCLIB to look for lyrics" }; // not cached: try again next time
    }
    cache.set(key, result);
    if (cache.size > 200) cache.delete(cache.keys().next().value);
    return result;
};
