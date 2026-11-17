const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('lyricsOverlay', {
    get: () => ipcRenderer.invoke('settings:get'),
    set: (patch) => ipcRenderer.send('settings:set', patch),
    action: (name) => ipcRenderer.send('settings:action', name),
    onUpdate: (fn) => ipcRenderer.on('settings:update', (_, data) => fn(data))
});
