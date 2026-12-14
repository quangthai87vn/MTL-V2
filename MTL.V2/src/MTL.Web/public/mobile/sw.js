// Only provide a connectivity notice. Never store API responses, orders or credentials.
self.addEventListener('fetch', event => {
  const request = event.request
  if (request.mode !== 'navigate' || !request.url.startsWith(self.registration.scope)) return
  event.respondWith(fetch(request).catch(() => new Response(
    `<!doctype html><html lang="vi"><meta charset="UTF-8">
    <meta name="viewport" content="width=device-width,initial-scale=1">
    <title>MTL TECHNOLOGY</title>
    <style>html{color-scheme:light dark}body{font:17px system-ui;text-align:center;padding:25vh 24px 0}strong{color:#e1273c}a{display:inline-block;background:#c91730;color:white;border-radius:15px;text-decoration:none;padding:14px 32px;margin-top:15px}</style>
    <strong>MTL TECHNOLOGY</strong><h2>Không có kết nối</h2>
    <p>Kiểm tra mạng để tiếp tục sử dụng ứng dụng.</p><a href="/mobile/">Thử lại</a></html>`,
    { headers: { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' } },
  )))
})
