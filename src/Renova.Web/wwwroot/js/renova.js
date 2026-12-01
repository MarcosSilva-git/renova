// Interop do Renova: localStorage, arquivo vinculado (File System Access API), download e atalhos.
// Todas as funções devolvem só valores simples (string/bool/null) para o lado .NET.

const supported = 'showSaveFilePicker' in window && 'showOpenFilePicker' in window;
const PICKER_TYPES = [{ description: 'Dados do Renova', accept: { 'application/json': ['.json'] } }];

let handle = null;   // arquivo vinculado
let pending = null;  // arquivo escolhido em "Abrir", aguardando confirmação da importação

// ---------- IndexedDB mínimo (guarda o handle entre visitas) ----------

function idb(mode, fn) {
  return new Promise((resolve, reject) => {
    const open = indexedDB.open('renova', 1);
    open.onupgradeneeded = () => open.result.createObjectStore('kv');
    open.onerror = () => reject(open.error);
    open.onsuccess = () => {
      const tx = open.result.transaction('kv', mode);
      const req = fn(tx.objectStore('kv'));
      tx.oncomplete = () => resolve(req?.result);
      tx.onerror = () => reject(tx.error);
    };
  });
}
const idbGet = (k) => idb('readonly', (s) => s.get(k));
const idbSet = (k, v) => idb('readwrite', (s) => s.put(v, k));
const idbDel = (k) => idb('readwrite', (s) => s.delete(k));

// ---------- localStorage ----------

export function storageGet(key) {
  try { return localStorage.getItem(key); } catch { return null; }
}

export function storageSet(key, value) {
  try { localStorage.setItem(key, value); return true; } catch { return false; }
}

// ---------- arquivo vinculado ----------

export function fsSupported() {
  return supported;
}

/** 'unsupported' | 'none' | 'saved' | 'permission' */
export async function initFile() {
  if (!supported) return 'unsupported';
  try { handle = (await idbGet('file')) ?? null; } catch { handle = null; }
  if (!handle) return 'none';
  const perm = await handle.queryPermission({ mode: 'readwrite' });
  return perm === 'granted' ? 'saved' : 'permission';
}

export function fileName() {
  return handle?.name ?? null;
}

export async function readFile() {
  if (!handle) return null;
  return (await handle.getFile()).text();
}

/** Precisa vir de um clique do usuário. */
export async function reconnectFile() {
  if (!handle) return false;
  return (await handle.requestPermission({ mode: 'readwrite' })) === 'granted';
}

/** 'saved' | 'aborted' | 'error' | 'permission' */
export async function createFile(json) {
  try {
    const h = await window.showSaveFilePicker({ suggestedName: 'renova.json', types: PICKER_TYPES });
    handle = h;
    await idbSet('file', h).catch(() => {});
    return await writeFile(json);
  } catch (err) {
    if (err?.name === 'AbortError') return 'aborted';
    console.error('[renova] createFile', err);
    return 'error';
  }
}

/** Devolve o texto do arquivo escolhido, ou null se o usuário cancelar. */
export async function pickFile() {
  try {
    const [h] = await window.showOpenFilePicker({ types: PICKER_TYPES, multiple: false });
    // pede escrita já, enquanto o clique do usuário ainda vale
    await h.requestPermission({ mode: 'readwrite' }).catch(() => {});
    pending = h;
    return await (await h.getFile()).text();
  } catch (err) {
    if (err?.name === 'AbortError') return null;
    throw err;
  }
}

export async function adoptPending() {
  if (!pending) return null;
  handle = pending;
  pending = null;
  await idbSet('file', handle).catch(() => {});
  return handle.name;
}

export function discardPending() {
  pending = null;
}

export async function unlinkFile() {
  handle = null;
  await idbDel('file').catch(() => {});
}

/** 'saved' | 'permission' | 'error' | 'none' */
export async function writeFile(json) {
  if (!handle) return 'none';
  try {
    const w = await handle.createWritable();
    await w.write(json);
    await w.close();
    return 'saved';
  } catch (err) {
    console.error('[renova] writeFile', err);
    return err?.name === 'NotAllowedError' ? 'permission' : 'error';
  }
}

// ---------- download / atalhos ----------

export function download(name, json) {
  const blob = new Blob([json], { type: 'application/json' });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  document.body.append(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

let shortcutsOn = false;
export function registerShortcuts() {
  if (shortcutsOn) return;
  shortcutsOn = true;
  document.addEventListener('keydown', (e) => {
    if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === 'k') {
      e.preventDefault();
      document.getElementById('search')?.focus();
    }
  });
}
