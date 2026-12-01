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

// App Check com Fraud Defense (antigo reCAPTCHA Enterprise): impede que a configuração pública
// seja usada fora deste site. Esta é a chave do SITE (pública); nada secreto fica no código.
const APP_CHECK_SITE_KEY = '6LcpTDwuAAAAAPF4c_jkA-EqP10inUU1LGgsitqm';

// Administrador: aprova os outros acessos. Precisa ser o mesmo e-mail de firestore.rules
// (aqui só decide o que a tela mostra; quem garante a segurança são as regras).
const ADMIN_EMAIL = 'marcosjoseoliveira.mj@gmail.com';

// ---------- localStorage ----------

export function storageGet(key) {
  try { return localStorage.getItem(key); } catch { return null; }
}

export function storageSet(key, value) {
  try { localStorage.setItem(key, value); return true; } catch { return false; }
}

// ---------- backup ----------

export function download(name, text) {
  const blob = new Blob([text], { type: 'application/json' });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  document.body.append(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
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

let fb = null;           // { auth, db, authMod, fsMod }
let unsubData = null;    // listener do documento de dados do usuário
let unsubAccess = null;  // listener do pedido de acesso do próprio usuário
let unsubList = null;    // listener da lista de pedidos (só admin)

const dataDoc = () => fb.fsMod.doc(fb.db, 'users', fb.auth.currentUser.uid, 'renova', 'data');
const accessDoc = (uid) => fb.fsMod.doc(fb.db, 'access', uid);

function stopListeners() {
  for (const off of [unsubData, unsubAccess, unsubList]) off?.();
  unsubData = unsubAccess = unsubList = null;
}

function watchData(dotnet) {
  if (unsubData) return;
  unsubData = fb.fsMod.onSnapshot(dataDoc(), (snap) => {
    if (snap.metadata.hasPendingWrites) return; // eco da nossa própria gravação
    dotnet.invokeMethodAsync('OnCloudData', snap.exists() ? (snap.data().json ?? null) : null);
  }, (err) => {
    console.error('[renova] firestore', err);
    dotnet.invokeMethodAsync('OnCloudError', err?.code ?? 'erro');
  });
}

function watchAccessList(dotnet) {
  const { fsMod, db } = fb;
  unsubList = fsMod.onSnapshot(fsMod.collection(db, 'access'), (snap) => {
    const list = snap.docs.map((d) => {
      const x = d.data();
      return {
        uid: d.id,
        email: x.email ?? '',
        name: x.name ?? '',
        photo: x.photo ?? '',
        status: x.status ?? 'pending',
        requestedAt: x.requestedAt?.toMillis?.() ?? 0,
      };
    });
    dotnet.invokeMethodAsync('OnAccessList', JSON.stringify(list));
  }, (err) => console.error('[renova] lista de acessos', err));
}

/** Inicializa o Firebase e avisa o .NET (OnAuthChanged, OnAccessChanged, OnCloudData, OnCloudError, OnAccessList). */
export async function cloudInit(dotnet) {
  try {
    const base = `https://www.gstatic.com/firebasejs/${FIREBASE_VERSION}`;
    const [appMod, authMod, fsMod] = await Promise.all([
      import(`${base}/firebase-app.js`),
      import(`${base}/firebase-auth.js`),
      import(`${base}/firebase-firestore.js`),
    ]);
    const app = appMod.initializeApp(FIREBASE_CONFIG);
    if (APP_CHECK_SITE_KEY) {
      try {
        const acMod = await import(`${base}/firebase-app-check.js`);
        acMod.initializeAppCheck(app, {
          provider: new acMod.ReCaptchaEnterpriseProvider(APP_CHECK_SITE_KEY),
          isTokenAutoRefreshEnabled: true,
        });
      } catch (err) {
        console.error('[renova] App Check', err);
      }
    }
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
      stopListeners();
      const isAdmin = !!user && user.emailVerified && user.email?.toLowerCase() === ADMIN_EMAIL;
      dotnet.invokeMethodAsync('OnAuthChanged', user?.email ?? null, isAdmin);
      if (!user) return;

      if (isAdmin) {
        dotnet.invokeMethodAsync('OnAccessChanged', 'approved');
        watchData(dotnet);
        watchAccessList(dotnet);
        return;
      }

      // demais contas: precisam de aprovação
      unsubAccess = fsMod.onSnapshot(accessDoc(user.uid), async (snap) => {
        if (!snap.exists()) {
          try {
            await fsMod.setDoc(accessDoc(user.uid), {
              email: user.email ?? '',
              name: user.displayName ?? '',
              photo: user.photoURL ?? '',
              status: 'pending',
              requestedAt: fsMod.serverTimestamp(),
            });
          } catch (err) {
            console.error('[renova] pedido de acesso', err);
            dotnet.invokeMethodAsync('OnCloudError', err?.code ?? 'erro');
          }
          return;
        }
        const status = snap.data().status ?? 'pending';
        dotnet.invokeMethodAsync('OnAccessChanged', status);
        if (status === 'approved') watchData(dotnet);
        else { unsubData?.(); unsubData = null; }
      }, (err) => {
        console.error('[renova] acesso', err);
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
  stopListeners();
  if (fb) await fb.authMod.signOut(fb.auth);
}

/** Grava o JSON inteiro no documento do usuário. Resolve quando o servidor confirma. */
export async function cloudSave(json) {
  if (!fb?.auth.currentUser) return false;
  try {
    let updatedAt = null;
    try { updatedAt = JSON.parse(json).updatedAt ?? null; } catch { /* só metadado */ }
    await fb.fsMod.setDoc(dataDoc(), { json, updatedAt, savedAt: fb.fsMod.serverTimestamp() });
    return true;
  } catch (err) {
    console.error('[renova] cloudSave', err);
    return false;
  }
}

// ---------- administração de acessos (as regras só permitem ao admin) ----------

/** status: 'approved' | 'blocked' | 'pending'. Devolve null ou o código do erro. */
export async function accessSetStatus(uid, status) {
  try {
    await fb.fsMod.updateDoc(accessDoc(uid), { status, decidedAt: fb.fsMod.serverTimestamp() });
    return null;
  } catch (err) {
    console.error('[renova] accessSetStatus', err);
    return err?.code ?? 'erro';
  }
}

export async function accessRemove(uid) {
  try {
    await fb.fsMod.deleteDoc(accessDoc(uid));
    return null;
  } catch (err) {
    console.error('[renova] accessRemove', err);
    return err?.code ?? 'erro';
  }
}
