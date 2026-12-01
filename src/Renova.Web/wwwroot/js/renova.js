// Interop do Renova: localStorage (cache offline), nuvem (Firebase) e atalhos. Todas as funções devolvem só valores simples (string/bool/null) para o lado .NET.

// Configuração pública do app web no Firebase. Não é segredo: quem protege os dados
// são as regras do Firestore (veja firestore.rules na raiz do repositório).
const FIREBASE_VERSION = '13.4.0';
const FIREBASE_CONFIG = {
  apiKey: 'AIzaSyB9qDkEdlmvL5RT7shFLwxaIIADHX7dnX4',
  authDomain: 'renova-web.firebaseapp.com',
  projectId: 'renova-web',
  storageBucket: 'renova-web.firebasestorage.app',
  messagingSenderId: '323395812573',
  appId: '1:323395812573:web:41d8503a2dd72dc91caf34',
};

// ---------- localStorage ----------

export function storageGet(key) {
  try { return localStorage.getItem(key); } catch { return null; }
}

export function storageSet(key, value) {
  try { localStorage.setItem(key, value); return true; } catch { return false; }
}

// ---------- atalhos ----------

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

// ---------- nuvem (Firebase Auth + Firestore) ----------
// O SDK é carregado sob demanda: se o CDN falhar, o resto do app continua funcionando offline.

let fb = null;        // { auth, db, authMod, fsMod }
let unsubDoc = null;  // listener do documento do usuário

const userDoc = () => fb.fsMod.doc(fb.db, 'users', fb.auth.currentUser.uid, 'renova', 'data');

/** Inicializa o Firebase e avisa o .NET (OnAuthChanged, OnCloudData, OnCloudError). */
export async function cloudInit(dotnet) {
  try {
    const base = `https://www.gstatic.com/firebasejs/${FIREBASE_VERSION}`;
    const [appMod, authMod, fsMod] = await Promise.all([
      import(`${base}/firebase-app.js`),
      import(`${base}/firebase-auth.js`),
      import(`${base}/firebase-firestore.js`),
    ]);
    const app = appMod.initializeApp(FIREBASE_CONFIG);
    const auth = authMod.getAuth(app);
    let db;
    try {
      // cache offline persistente: gravações feitas sem internet sobem quando a conexão volta
      db = fsMod.initializeFirestore(app, {
        localCache: fsMod.persistentLocalCache({ tabManager: fsMod.persistentMultipleTabManager() }),
      });
    } catch {
      db = fsMod.getFirestore(app);
    }
    fb = { auth, db, authMod, fsMod };
    authMod.getRedirectResult(auth).catch(() => {});

    authMod.onAuthStateChanged(auth, (user) => {
      unsubDoc?.();
      unsubDoc = null;
      dotnet.invokeMethodAsync('OnAuthChanged', user?.email ?? null);
      if (!user) return;
      unsubDoc = fsMod.onSnapshot(userDoc(), (snap) => {
        if (snap.metadata.hasPendingWrites) return; // eco da nossa própria gravação
        dotnet.invokeMethodAsync('OnCloudData', snap.exists() ? (snap.data().json ?? null) : null);
      }, (err) => {
        console.error('[renova] firestore', err);
        dotnet.invokeMethodAsync('OnCloudError', err?.code ?? 'erro');
      });
    });
    return true;
  } catch (err) {
    console.error('[renova] Firebase indisponível', err);
    return false;
  }
}

/** null = ok (ou redirecionando) | 'cancelado' | código de erro */
export async function cloudSignIn() {
  if (!fb) return 'indisponivel';
  const { auth, authMod } = fb;
  const provider = new authMod.GoogleAuthProvider();
  provider.setCustomParameters({ prompt: 'select_account' });
  try {
    await authMod.signInWithPopup(auth, provider);
    return null;
  } catch (err) {
    const code = err?.code ?? 'erro';
    if (code === 'auth/popup-blocked' || code === 'auth/operation-not-supported-in-this-environment') {
      await authMod.signInWithRedirect(auth, provider);
      return null;
    }
    if (code === 'auth/popup-closed-by-user' || code === 'auth/cancelled-popup-request') return 'cancelado';
    console.error('[renova] login', err);
    return code;
  }
}

export async function cloudSignOut() {
  if (fb) await fb.authMod.signOut(fb.auth);
}

/** Grava o JSON inteiro no documento do usuário. Resolve quando o servidor confirma. */
export async function cloudSave(json) {
  if (!fb?.auth.currentUser) return false;
  try {
    let updatedAt = null;
    try { updatedAt = JSON.parse(json).updatedAt ?? null; } catch { /* só metadado */ }
    await fb.fsMod.setDoc(userDoc(), { json, updatedAt, savedAt: fb.fsMod.serverTimestamp() });
    return true;
  } catch (err) {
    console.error('[renova] cloudSave', err);
    return false;
  }
}
