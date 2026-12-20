window.__alekSave = function(jsonString) {
    try {
        if (window.chrome && window.chrome.webview && window.chrome.webview.postMessage) {
            window.chrome.webview.postMessage({ op: 'save', data: jsonString });
            return true;
        }
    } catch(e) { console.error('alekSave köprü hatası:', e); }
    return false;
};
window.__alekReveal = function() {
    try {
        if (window.chrome && window.chrome.webview && window.chrome.webview.postMessage) {
            window.chrome.webview.postMessage({ op: 'reveal' });
        }
    } catch(e) {}
};
// ==========================================

// ====== YENİ DOSYA SİSTEMİ KÖPRÜSÜ (Promise tabanlı) ======
window.__alekPending = {};
window.__alekReqId = 0;

// Release build'inde de JS bootstrap hatalarını native log'a taşı.
window.__alekNativeLog = function(message) {
    try {
        window.chrome.webview.postMessage({ op: 'core.log', data: String(message || '') });
    } catch (_) {}
};
window.addEventListener('error', function(e) {
    window.__alekNativeLog('window.error: ' + (e.message || 'unknown') + ' @ ' + (e.filename || '') + ':' + (e.lineno || 0) + ':' + (e.colno || 0));
});
window.addEventListener('unhandledrejection', function(e) {
    var reason = e && e.reason;
    var text = reason && reason.stack ? reason.stack : String(reason || 'unknown');
    window.__alekNativeLog('unhandledrejection: ' + text);
});

window.__alekDispatch = function(id, result) {
    var pending = window.__alekPending[id];
    if (pending) {
        try { if (pending.timer) clearTimeout(pending.timer); } catch (_) {}
        pending.resolve(result);
        delete window.__alekPending[id];
    }
};

window.__alekAPI = function(op, payload) {
    return new Promise(function(resolve) {
        var id = '__alek_' + (++window.__alekReqId);
        // Dosya/DB başlangıç çağrıları sonsuza kadar askıda kalmasın.
        // Kullanıcı etkileşimi bekleyen seçiciler ve import/export işlemleri
        // zaman aşımına tabi değildir.
        var interactive = /^(pickExternalMedia|data\.import|data\.export)$/i.test(String(op || ''));
        var pending = { resolve: resolve, timer: null };
        if (!interactive) {
            pending.timer = setTimeout(function() {
                if (!window.__alekPending[id]) return;
                delete window.__alekPending[id];
                window.__alekNativeLog('bridge timeout: ' + op);
                resolve({ ok: false, error: 'bridge_timeout', op: op });
            }, 15000);
        }
        window.__alekPending[id] = pending;
        try {
            window.chrome.webview.postMessage(JSON.stringify({ op: op, id: id, payload: payload || {} }));
        } catch(e) {
            try { if (pending.timer) clearTimeout(pending.timer); } catch (_) {}
            delete window.__alekPending[id];
            window.__alekNativeLog('bridge unavailable: ' + (e && e.message ? e.message : e));
            resolve({ ok: false, error: 'bridge_unavailable', op: op });
        }
    });
};

// Yardımcı fonksiyonlar
window.__alekReadText = function(p) { return window.__alekAPI('fs.readText', { path: p }); };
window.__alekWriteText = function(p, c) { return window.__alekAPI('fs.writeText', { path: p, content: c }); };
window.__alekReadJson = function(p) { return window.__alekAPI('fs.readJson', { path: p }); };
window.__alekWriteJson = function(p, d) { return window.__alekAPI('fs.writeJson', { path: p, data: d }); };
window.__alekList = function(p) { return window.__alekAPI('fs.list', { path: p || '' }); };
window.__alekExists = function(p) { return window.__alekAPI('fs.exists', { path: p }); };
window.__alekMkdir = function(p) { return window.__alekAPI('fs.mkdir', { path: p }); };
window.__alekDelete = function(p) { return window.__alekAPI('fs.delete', { path: p }); };
window.__alekMove = function(source, destination) { return window.__alekAPI('fs.move', { source: source, destination: destination }); };
window.__alekDeleteTree = function(p) { return window.__alekAPI('fs.deleteTree', { path: p }); };
window.__alekWriteBinary = function(p, b64) { return window.__alekAPI('fs.writeBinary', { path: p, base64: b64 }); };
window.__alekLoad = function(p) { return window.__alekAPI('alek.load', { path: p }); };
window.__alekRegistryRead = function() { return window.__alekAPI('db.registry.read', {}); };
window.__alekRegistryWrite = function(data) { return window.__alekAPI('db.registry.write', { data: data }); };
window.__alekGameEnsure = function(folder, mode) { return window.__alekAPI('db.game.ensure', { folder: folder, mode: mode }); };
window.__alekGameRead = function(folder, key) { return window.__alekAPI('db.game.read', { folder: folder, key: key }); };
window.__alekGameWrite = function(folder, key, data) { return window.__alekAPI('db.game.write', { folder: folder, key: key, data: data }); };
window.__alekGameHasDocument = function(folder, key) { return window.__alekAPI('db.game.hasDocument', { folder: folder, key: key }); };
window.__alekGameDelete = function(folder) { return window.__alekAPI('db.game.delete', { folder: folder }); };
window.__alekGameRename = function(oldFolder, newFolder) { return window.__alekAPI('db.game.rename', { oldFolder: oldFolder, newFolder: newFolder }); };
window.__alekDataExport = function() { return window.__alekAPI('data.export', {}); };
window.__alekDataImport = function() { return window.__alekAPI('data.import', {}); };

// Core harici medya yardımcıları.
// Dış yol yalnız dosya seçimi ve paket içine kopyalama süresince
// geçicidir; kalıcı oyun kaydına mutlak Windows yolu yazılmaz.
window.__alekMediaLinkMode = 'portable-copy';
window.__alekPickExternalMedia = function(options) {
    return window.__alekAPI('pickExternalMedia', options || {});
};
window.__alekProbeExternalMedia = function(path) {
    return window.__alekAPI('probeExternalMedia', { path: path });
};
window.__alekExternalMediaUrl = function(path) {
    if (!path) return '';
    return 'https://alek-external.local/media?path=' + encodeURIComponent(String(path));
};
// ===========================================================

const style = document.createElement('style');
style.innerHTML = '.alek-msg { position:fixed; top:20px; left:50%; transform:translateX(-50%); background:rgba(5,10,20,0.95); border:1px solid #3A7BD5; color:#E0E0E0; padding:15px 30px; border-radius:8px; box-shadow: 0 0 20px rgba(58,123,213,0.5); font-family:Consolas; z-index:9999; }';
document.head.appendChild(style);
// Not: window.Notice'i .alek dosyası kendi shim'inde override edecek;
// burada sadece fallback olarak duruyor (script yüklenmezse diye).
if (typeof window.Notice !== 'function') {
    window.alert = window.Notice = function(msg) {
        const b = document.createElement('div'); b.className='alek-msg'; b.innerText=msg; document.body.appendChild(b);
        setTimeout(() => b.remove(), 4000);
    };
}
