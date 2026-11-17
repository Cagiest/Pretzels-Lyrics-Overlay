// Spicy Lyrics requests for the app (Spicy.cs finds the Spotify id). Made from this page because the key only
// works from the websites allowed for it, and this page is https://app.pretzel. The app posts
// { channel: 'spicy', value: { req, id, key } }; the answer goes back as { type: 'spicy', req, status, lyrics }.
// status 0: refused before an answer could be read (wrong key, this address not allowed for it, or its limit).
(() => {
    if (!window.chrome || !window.chrome.webview) return;

    // Spicy's lyrics in the overlay's format (the same conversion as the LiquidCloud userscript's)
    const toLyrics = (body) => {
        const who = body.UploadAttribution && body.UploadAttribution.Uploader ? ` • synced by ${body.UploadAttribution.Uploader.username}` : '';
        const provider = { spicy_lyrics: 'Spicy Lyrics', apple_music: 'Apple Music (via Spicy Lyrics)', spotify: 'Spotify (via Spicy Lyrics)' }[body.source] || 'Spicy Lyrics';
        const credit = `Lyrics from ${provider}${body.source === 'spicy_lyrics' ? who : ''}`;
        if (body.Type === 'Syllable') {
            const lines = (body.Content || []).filter(l => l.Lead && l.Lead.Syllables && l.Lead.Syllables.length).map((l) => {
                const toWords = (group, bg) => (group.Syllables || []).map(s => ({ t: s.StartTime, e: s.EndTime, text: s.Text, glue: !!s.IsPartOfWord, bg }));
                let words = toWords(l.Lead, 0);
                let start = l.Lead.StartTime;
                let end = l.Lead.EndTime;
                (l.Background || []).forEach((group, n) => {
                    const extra = toWords(group, n + 1);
                    if (!extra.length) return;
                    words = words.concat(extra);
                    start = Math.min(start, extra[0].t);
                    end = Math.max(end, extra[extra.length - 1].e);
                });
                return { t: start, end, right: !!l.OppositeAligned, words, text: words.filter(w => !w.bg).map(w => w.text + (w.glue ? '' : ' ')).join('').trim() };
            });
            return lines.length ? { synced: true, lines, credit } : null;
        }
        if (body.Type === 'Line') {
            // only line times: the words get estimated times (spread over the line by length, as for LRCLIB),
            // so they still light up one by one
            const content = body.Content || [];
            const lines = content.map((l, i) => {
                const text = l.Text || '';
                const parts = text.split(/\s+/).filter(Boolean);
                const next = content[i + 1] ? content[i + 1].StartTime : null;
                const room = l.EndTime > l.StartTime ? l.EndTime - l.StartTime : next != null ? Math.max(0.4, next - l.StartTime) : 4;
                const span = Math.min(room, Math.max(1.2, parts.length * 0.55));
                const total = parts.reduce((sum, w) => sum + w.length + 1, 0);
                let at = l.StartTime;
                const words = parts.map((w) => { const len = span * (w.length + 1) / total; const word = { t: at, e: at + len, text: w, glue: false, bg: 0 }; at += len; return word; });
                return { t: l.StartTime, end: l.EndTime, right: !!l.OppositeAligned, text, words: words.length ? words : undefined };
            });
            return lines.length ? { synced: true, lines, credit } : null;
        }
        if (body.Type === 'Static') {
            const lines = (body.Lines || []).map(l => ({ t: 0, text: l.Text || '' }));
            return lines.length ? { synced: false, lines, credit } : null;
        }
        return null;
    };

    window.chrome.webview.addEventListener('message', async (e) => {
        const m = e.data || {};
        if (m.channel !== 'spicy' || !m.value) return;
        const { req, id, key } = m.value;
        let status = 0, lyrics = null;
        if (/^[A-Za-z0-9]{22}$/.test(id || '')) {
            try {
                const res = await fetch(`https://api.spicylyrics.org/v1/lyrics/${id}`, { headers: { Authorization: `Bearer ${key}` } });
                status = res.status;
                if (res.ok) {
                    const data = await res.json();
                    lyrics = toLyrics(data.Body || data);
                }
            } catch (err) { status = 0; }
        } else status = 400;
        window.chrome.webview.postMessage({ type: 'spicy', req, status, lyrics });
    });
})();
