import test from 'node:test';
import assert from 'node:assert/strict';
import http from 'node:http';
import Bridge from '../core/src/bridge/host-bridge.js';
import { isPrivateOrBlockedIp, createProxyServer } from '../wps-js/proxy.mjs';

test('SSRF IP filter blocks IPv4 private, CGNAT, cloud metadata, IPv6 ULA/link-local & IPv4-mapped IPv6', () => {
  const mustBlock = [
    '127.0.0.1',
    '10.0.0.1',
    '172.16.0.1',
    '172.31.255.254',
    '192.168.1.10',
    '169.254.169.254',
    '100.64.0.1',
    '100.100.100.200',
    '0.0.0.0',
    '::1',
    '::',
    'fc00::1',
    'fd12:3456::1',
    'fe80::1',
    '::ffff:127.0.0.1',
    '::ffff:7f00:1',
    '::ffff:169.254.169.254',
    '::ffff:a9fe:a9fe',
    '::ffff:100.100.100.200'
  ];
  for (const ip of mustBlock) {
    assert.equal(isPrivateOrBlockedIp(ip), true, `Expected ${ip} to be blocked`);
  }

  const mustAllow = [
    '8.8.8.8',
    '1.1.1.1',
    '20.112.250.133',
    '2001:4860:4860::8888'
  ];
  for (const ip of mustAllow) {
    assert.equal(isPrivateOrBlockedIp(ip), false, `Expected ${ip} to be allowed`);
  }
});

function httpJson(port, path, method, headers, body) {
  return new Promise((resolve, reject) => {
    const req = http.request({ host: '127.0.0.1', port, path, method, headers }, (res) => {
      let data = '';
      res.on('data', (c) => { data += c; });
      res.on('end', () => resolve({ status: res.statusCode, headers: res.headers, body: data }));
    });
    req.on('error', reject);
    if (body) req.write(body);
    req.end();
  });
}

test('the HTTP bridge authenticates only to the local proxy and refuses token redirects', async t => {
  async function listen(server) {
    await new Promise((resolve, reject) => {
      server.once('error', reject);
      server.listen(0, '127.0.0.1', resolve);
    });
    t.after(() => new Promise(resolve => {
      server.close(resolve);
      server.closeAllConnections();
    }));
    return 'http://127.0.0.1:' + server.address().port;
  }

  const received = [];
  const service = await listen(http.createServer((req, res) => {
    received.push([req.url, req.headers['x-proxy-token']]);
    req.resume();
    if (req.url === '/redirect') res.writeHead(307, { Location: '/unexpected' });
    res.end('{"text":"synthetic"}');
  }));

  // The proxy reads its port list on import. Use an isolated module instance
  // so the only permitted local destination is this test's ephemeral port.
  const saved = process.env.ALLOW_LOCAL_PORTS;
  let local;
  try {
    process.env.ALLOW_LOCAL_PORTS = new URL(service).port;
    local = await import('../wps-js/proxy.mjs?loopback');
  } finally {
    if (saved === undefined) delete process.env.ALLOW_LOCAL_PORTS;
    else process.env.ALLOW_LOCAL_PORTS = saved;
  }
  const proxy = await listen(local.createProxyServer({ token: 'test-only' })) + '/proxy';
  const bridge = Bridge.createBridge();
  const send = (corsProxyUrl, corsProxyToken) => bridge.call('http.request', {
    request: { url: service + '/translate', method: 'POST', body: 'example' },
    corsProxyUrl, corsProxyToken, timeoutMs: 3000
  });
  assert.equal((await send(proxy, 'wrong')).status, 401);
  assert.equal((await send(proxy, 'test-only')).status, 200);
  assert.equal((await send('', 'test-only')).status, 200);
  await assert.rejects(send(service + '/redirect', 'test-only'));
  assert.deepEqual(received, [
    ['/translate', undefined], ['/translate', undefined], ['/redirect', 'test-only']
  ]);
});

test('Proxy server enforces /health, CORS origin allowlist, X-Proxy-Token & SSRF rejection', async () => {
  const srv = createProxyServer({ token: 'secret-tok-123' });
  await new Promise((resolve) => srv.listen(0, '127.0.0.1', resolve));
  const port = srv.address().port;

  try {
    // 1. /health endpoint works
    const h = await httpJson(port, '/health', 'GET', {}, null);
    assert.equal(h.status, 200);
    assert.equal(JSON.parse(h.body).ok, true);

    // 2. Arbitrary web origin rejected with 403
    const evil = await httpJson(port, '/proxy', 'POST', {
      'Origin': 'https://evil.example',
      'X-Proxy-Token': 'secret-tok-123',
      'Content-Type': 'application/json'
    }, JSON.stringify({ url: 'https://api.deepseek.com/v1/models', method: 'GET' }));
    assert.equal(evil.status, 403);

    // 3. Missing token rejected with 401
    const noTok = await httpJson(port, '/proxy', 'POST', {
      'Origin': 'http://127.0.0.1:8080',
      'Content-Type': 'application/json'
    }, JSON.stringify({ url: 'https://api.deepseek.com/v1/models', method: 'GET' }));
    assert.equal(noTok.status, 401);

    // 4. SSRF to localhost/metadata rejected with 403
    const ssrf = await httpJson(port, '/proxy', 'POST', {
      'Origin': 'http://127.0.0.1:8080',
      'X-Proxy-Token': 'secret-tok-123',
      'Content-Type': 'application/json'
    }, JSON.stringify({ url: 'http://169.254.169.254/latest/meta-data/', method: 'GET' }));
    assert.equal(ssrf.status, 403);
  } finally {
    await new Promise((resolve) => srv.close(resolve));
  }
});
