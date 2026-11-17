// Listen together, the connection (the app decides everything else: Session.cs). Peer to peer over WebRTC with
// PeerJS: its free public service only introduces the two computers (and relays when a network blocks a direct
// link); what's playing goes straight between them.
// The app posts { channel: 'session', value: { cmd: 'host', id } | { cmd: 'join', id } | { cmd: 'stop' } |
// { cmd: 'send', data } } and hears back { type: 'session', event, ... }.
(() => {
    if (!window.chrome || !window.chrome.webview || typeof Peer === 'undefined') return;
    if (new URLSearchParams(location.search).get('part') === 'info') return; // only the lyrics page runs it

    let peer = null;
    let mode = '';
    let target = '';         // the id hosted, or the host's id being joined
    let links = [];           // hosting: everyone listening
    let link = null;          // joining: the link to the host
    let last = null;          // hosting: the latest state, for whoever connects next
    let retry = null;
    const tell = (m) => window.chrome.webview.postMessage(Object.assign({ type: 'session' }, m));

    const stop = () => {
        clearTimeout(retry);
        retry = null;
        const old = peer;
        peer = null; links = []; link = null; last = null;
        if (old) { try { old.destroy(); } catch (e) {} }
    };

    const again = (ms) => {
        clearTimeout(retry);
        retry = setTimeout(() => { if (mode === 'join') join(target); else if (mode === 'host') host(target); }, ms);
    };

    const host = (id) => {
        stop();
        mode = 'host';
        target = id;
        const me = peer = new Peer(id, { debug: 0 });
        me.on('open', () => tell({ event: 'open' }));
        me.on('connection', (c) => {
            c.on('open', () => {
                links.push(c);
                tell({ event: 'peers', count: links.length });
                if (last) c.send(last);
            });
            const gone = () => {
                if (!links.includes(c)) return;
                links = links.filter(x => x !== c);
                tell({ event: 'peers', count: links.length });
            };
            c.on('close', gone);
            c.on('error', gone);
        });
        // lost touch with the introducer: links already made keep working; reconnect for new friends
        me.on('disconnected', () => { setTimeout(() => { if (peer === me && !me.destroyed) { try { me.reconnect(); } catch (e) {} } }, 3000); });
        me.on('error', (e) => {
            if (peer !== me) return;
            if (e.type === 'unavailable-id') { tell({ event: 'taken' }); return; }
            tell({ event: 'error', message: e.type === 'network' || e.type === 'server-error' ? 'can\'t reach the connection service' : String(e.type || e.message || e) });
            if (e.type === 'network' || e.type === 'server-error' || e.type === 'socket-error' || e.type === 'socket-closed') again(5000);
        });
    };

    const join = (id) => {
        stop();
        mode = 'join';
        target = id;
        const me = peer = new Peer({ debug: 0 });
        me.on('open', () => {
            const c = link = me.connect(id, { reliable: true });
            c.on('open', () => tell({ event: 'joined' }));
            c.on('data', (data) => { if (peer === me) tell({ event: 'data', data }); });
            c.on('close', () => { if (peer === me) { tell({ event: 'left' }); again(4000); } });
        });
        me.on('error', (e) => {
            if (peer !== me) return;
            if (e.type === 'peer-unavailable') tell({ event: 'unavailable' });
            else tell({ event: 'error', message: e.type === 'network' || e.type === 'server-error' ? 'can\'t reach the connection service' : String(e.type || e.message || e) });
            again(5000);
        });
    };

    window.chrome.webview.addEventListener('message', (e) => {
        const m = e.data || {};
        if (m.channel !== 'session' || !m.value) return;
        const v = m.value;
        if (v.cmd === 'host') host(v.id);
        else if (v.cmd === 'join') join(v.id);
        else if (v.cmd === 'stop') { mode = ''; stop(); }
        else if (v.cmd === 'send' && mode === 'host') {
            last = v.data;
            links.forEach((c) => { if (c.open) { try { c.send(v.data); } catch (err) {} } });
        }
    });
})();
