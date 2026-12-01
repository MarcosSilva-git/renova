// Em desenvolvimento o service worker não faz cache (para não atrapalhar o dotnet watch).
// A versão publicada é service-worker.published.js.
self.addEventListener('fetch', () => { });
