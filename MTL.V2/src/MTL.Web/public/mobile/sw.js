// Only provide a connectivity notice. Never store API responses, orders or credentials.
// Control new navigations immediately, including in old tabs, without reloading them.
self.addEventListener('install', event => event.waitUntil(self.skipWaiting()))
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()))

self.addEventListener('fetch', event => {
  const request = event.request
  if (request.method !== 'GET' || request.mode !== 'navigate') return
  const url = new URL(request.url)
  if (url.origin !== self.location.origin ||
      !/^\/(?:(?:sales(?:\/quotes)?|mobile|products|customers|trade-ins|reports|login|change-password|settings|inventory|purchases|marketing|employees)\/?|mobile\/index\.html|index\.html)?$/.test(url.pathname)) return
  // A failed worker fetch is not proof that the device is offline. Let the
  // browser handle online navigations directly, including embedded browsers.
  if (self.navigator.onLine !== false) return
  event.respondWith(new Response(
    `<!doctype html><html lang="vi"><meta charset="UTF-8">
    <meta name="viewport" content="width=device-width,initial-scale=1">
    <title>MTL TECHNOLOGY</title>
    <style>html{color-scheme:light dark}body{font:17px system-ui;text-align:center;padding:25vh 24px 0}strong{color:#e1273c}a{display:inline-block;background:#c91730;color:white;border-radius:15px;text-decoration:none;padding:14px 32px;margin-top:15px}</style>
    <strong>MTL TECHNOLOGY</strong><h2>Không có kết nối</h2>
    <p>Kiểm tra mạng để tiếp tục sử dụng ứng dụng.</p><a href="" onclick="location.reload();return false">Thử lại</a>
    <script>addEventListener('online', () => location.reload(), { once:true })</script></html>`,
    { headers: { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' } },
  ))
})
