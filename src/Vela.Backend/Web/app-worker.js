// Keeps every file of the application on the device, so that it starts without a connection.
const cacheName = "__CACHE__";
const files = __FILES__;
const scope = self.registration.scope;
// The digest is part of the key, so a new version downloads only the files that changed.
const key = name => new URL(name + "?" + encodeURIComponent(files[name]), scope).href;

async function install() {
    const cache = await caches.open(cacheName);
    const stored = new Set((await cache.keys()).map(request => request.url));
    await Promise.all(Object.keys(files).filter(name => !stored.has(key(name))).map(async name => {
        const response = await fetch(new URL(name, scope), { cache: "no-cache", integrity: files[name] });
        if (!response.ok) throw new Error(`${name}: ${response.status}`);
        // A page cannot start from a response that the server redirected.
        await cache.put(key(name), new Response(response.body, { headers: response.headers }));
    }));
    // The page looks for a new version only after it has loaded everything, so the next visit can use this one.
    await self.skipWaiting();
}

async function clean() {
    const cache = await caches.open(cacheName);
    const current = new Set(Object.keys(files).map(key));
    await Promise.all((await cache.keys()).filter(request => !current.has(request.url)).map(request => cache.delete(request)));
    await self.clients.claim();
}

async function answer(name, request) {
    const cache = await caches.open(cacheName);
    return await cache.match(key(name), { ignoreVary: true }) ?? fetch(request);
}

self.addEventListener("install", event => event.waitUntil(install()));
self.addEventListener("activate", event => event.waitUntil(clean()));
self.addEventListener("fetch", event => {
    const { request } = event;
    const address = request.url.split(/[?#]/)[0];
    if (request.method !== "GET" || !address.startsWith(scope)) return;
    const path = decodeURI(address.slice(scope.length));
    const name = path === "" || path === "index.html" ? "./" : path;
    if (Object.hasOwn(files, name)) event.respondWith(answer(name, request));
});
