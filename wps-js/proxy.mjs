#!/usr/bin/env node
/**
 * Hardened zero-dependency local HTTP forwarder for WPS JSAPI (macOS/Linux/Win)
 * when calling APIs that do not send browser CORS headers (e.g., Anthropic, DeepL, Baidu, Tencent, Youdao).
 *
 * Security & Reliability Hardening:
 *  - Binds strictly to 127.0.0.1
 *  - Strict CORS origin allowlist: only `null`, `file://`, `http://127.0.0.1*`, `http://localhost*`, or ALLOW_ORIGIN
 *  - Full SSRF protection: blocks IPv4 private/loopback/link-local/CGNAT(100.64/10)/multicast, IPv6 private/link-local/loopback/IPv4-mapped(::ffff:*)
 *  - Pinned-IP custom DNS lookup eliminates TOCTOU DNS rebinding
 *  - Supports HTTP_PROXY / HTTPS_PROXY upstream corporate proxy chaining
 *  - Automatic gzip/deflate decompression, Retry-After forwarding, 10 MiB byte cap, 90s timeout, GET /health
 */
import http from 'node:http';
import https from 'node:https';
import dns from 'node:dns';
import net from 'node:net';
import zlib from 'node:zlib';
import { URL } from 'node:url';

const PORT = parseInt(process.env.PORT || '18923', 10);
const MAX_BYTES = 10 * 1024 * 1024;
const UPSTREAM_TIMEOUT_MS = 90_000;
const PROXY_TOKEN = process.env.PROXY_TOKEN || '';
const EXTRA_ORIGINS = new Set(
  String(process.env.ALLOW_ORIGIN || '')
    .split(',')
    .map((s) => s.trim())
    .filter(Boolean)
);
const ALLOWED_LOCAL_PORTS = new Set(
  String(process.env.ALLOW_LOCAL_PORTS || '11434,1234,8000,8080')
    .split(',')
    .map((s) => parseInt(s.trim(), 10))
    .filter((n) => Number.isFinite(n) && n > 0)
);

function isAllowedOrigin(origin) {
  if (!origin || origin === 'null') return true;
  if (origin.startsWith('file://')) return true;
  if (/^https?:\/\/(127\.0\.0\.1|localhost)(:\d+)?$/i.test(origin)) return true;
  if (EXTRA_ORIGINS.has(origin)) return true;
  return false;
}

function isPrivateIpv4(ip) {
  const p = ip.split('.').map(Number);
  if (p.length !== 4 || p.some((n) => !Number.isFinite(n) || n < 0 || n > 255)) return true;
  if (p[0] === 0 || p[0] === 10 || p[0] === 127) return true;
  if (p[0] === 100 && p[1] >= 64 && p[1] <= 127) return true; // CGNAT / Alibaba Cloud ECS metadata 100.100.100.200
  if (p[0] === 169 && p[1] === 254) return true; // AWS/GCP/Azure link-local metadata
  if (p[0] === 172 && p[1] >= 16 && p[1] <= 31) return true;
  if (p[0] === 192 && p[1] === 168) return true;
  if (p[0] >= 224) return true; // Multicast & reserved
  return false;
}

function extractMappedIpv4FromIpv6(low) {
  // Dotted form ::ffff:127.0.0.1
  const mDot = low.match(/^(?:0:0:0:0:0:ffff:|::ffff:)(\d+\.\d+\.\d+\.\d+)$/);
  if (mDot) return mDot[1];
  // Hex form ::ffff:7f00:1 (Node URL canonical form!)
  const mHex = low.match(/^(?:0:0:0:0:0:ffff:|::ffff:)([0-9a-f]{1,4}):([0-9a-f]{1,4})$/);
  if (mHex) {
    const hi = parseInt(mHex[1], 16);
    const lo = parseInt(mHex[2], 16);
    return `${(hi >> 8) & 255}.${hi & 255}.${(lo >> 8) & 255}.${lo & 255}`;
  }
  return null;
}

export function isPrivateOrBlockedIp(ip) {
  if (!ip) return true;
  const clean = String(ip).replace(/^\[|\]$/g, '').split('%')[0].trim().toLowerCase();
  if (net.isIPv4(clean)) return isPrivateIpv4(clean);
  if (!net.isIPv6(clean)) return true;
  const mappedV4 = extractMappedIpv4FromIpv6(clean);
  if (mappedV4) return isPrivateIpv4(mappedV4);
  if (clean === '::' || clean === '::1' || clean === '0:0:0:0:0:0:0:0' || clean === '0:0:0:0:0:0:0:1') return true;
  if (clean.startsWith('fe8') || clean.startsWith('fe9') || clean.startsWith('fea') || clean.startsWith('feb')) return true; // fe80::/10
  if (clean.startsWith('fc') || clean.startsWith('fd')) return true; // fc00::/7 ULA
  if (clean.startsWith('ff')) return true; // Multicast
  return false;
}

function sendJson(res, statusCode, obj) {
  if (res.headersSent || res.writableEnded) return;
  res.writeHead(statusCode, { 'Content-Type': 'application/json; charset=utf-8' });
  res.end(JSON.stringify(obj));
}

function parseRetryAfterMs(headerVal) {
  if (!headerVal) return 0;
  const s = String(headerVal).trim();
  const secs = Number(s);
  if (Number.isFinite(secs) && secs >= 0) return Math.min(60000, Math.round(secs * 1000));
  const dt = Date.parse(s);
  if (Number.isFinite(dt)) return Math.max(0, Math.min(60000, dt - Date.now()));
  return 0;
}

async function validateAndPinTargetUrl(rawUrl) {
  const target = new URL(rawUrl);
  if (target.protocol !== 'http:' && target.protocol !== 'https:') {
    throw new Error('Only http/https URLs are allowed');
  }
  const host = target.hostname.replace(/^\[|\]$/g, '').toLowerCase();
  const port = target.port ? parseInt(target.port, 10) : (target.protocol === 'https:' ? 443 : 80);

  if (host === 'localhost' || host === '127.0.0.1' || host === '::1') {
    if (!ALLOWED_LOCAL_PORTS.has(port)) {
      throw new Error(`Blocked localhost port ${port} (set ALLOW_LOCAL_PORTS to allow)`);
    }
    const pinnedIp = host === '::1' ? '::1' : '127.0.0.1';
    return { target, host, port, pinnedIp, pinnedFamily: host === '::1' ? 6 : 4, isLocal: true };
  }

  if (net.isIP(host)) {
    if (isPrivateOrBlockedIp(host)) {
      throw new Error(`Blocked private/metadata IP destination: ${host}`);
    }
    return { target, host, port, pinnedIp: host, pinnedFamily: net.isIP(host), isLocal: false };
  }

  const resolved = await dns.promises.lookup(host, { all: true });
  if (!resolved || resolved.length === 0) throw new Error(`DNS resolution failed for ${host}`);
  for (const r of resolved) {
    if (isPrivateOrBlockedIp(r.address)) {
      throw new Error(`Blocked private/metadata IP destination: ${r.address}`);
    }
  }
  return { target, host, port, pinnedIp: resolved[0].address, pinnedFamily: resolved[0].family, isLocal: false };
}

function getUpstreamProxyUrl(protocol, isLocal) {
  if (isLocal) return null;
  const raw = protocol === 'https:'
    ? (process.env.HTTPS_PROXY || process.env.https_proxy || process.env.HTTP_PROXY || process.env.http_proxy)
    : (process.env.HTTP_PROXY || process.env.http_proxy);
  if (!raw || !raw.trim()) return null;
  try { return new URL(raw.trim()); } catch { return null; }
}

function openTunnelViaProxy(proxyUrl, targetHost, targetPort, timeoutMs) {
  return new Promise((resolve, reject) => {
    const pClient = proxyUrl.protocol === 'https:' ? https : http;
    const headers = { Host: `${targetHost}:${targetPort}` };
    if (proxyUrl.username || proxyUrl.password) {
      const cred = Buffer.from(`${decodeURIComponent(proxyUrl.username)}:${decodeURIComponent(proxyUrl.password)}`).toString('base64');
      headers['Proxy-Authorization'] = `Basic ${cred}`;
    }
    const req = pClient.request({
      host: proxyUrl.hostname,
      port: proxyUrl.port || (proxyUrl.protocol === 'https:' ? 443 : 80),
      method: 'CONNECT',
      path: `${targetHost}:${targetPort}`,
      headers,
      timeout: timeoutMs
    });
    req.on('connect', (res, socket) => {
      if (res.statusCode === 200) resolve(socket);
      else { socket.destroy(); reject(new Error(`Proxy CONNECT failed: HTTP ${res.statusCode}`)); }
    });
    req.on('timeout', () => req.destroy(new Error('Proxy CONNECT timed out')));
    req.on('error', reject);
    req.end();
  });
}

function decodeCompressedBuffer(buf, encoding) {
  const enc = String(encoding || '').toLowerCase().trim();
  if (enc === 'gzip') return zlib.gunzipSync(buf);
  if (enc === 'deflate') return zlib.inflateSync(buf);
  if (enc === 'br' && typeof zlib.brotliDecompressSync === 'function') return zlib.brotliDecompressSync(buf);
  return buf;
}

export function createProxyServer(opts = {}) {
  const token = opts && opts.token !== undefined ? String(opts.token) : PROXY_TOKEN;
  return http.createServer((req, res) => {
    const origin = req.headers.origin;
    if (origin && !isAllowedOrigin(origin)) {
      sendJson(res, 403, { error: 'Forbidden CORS origin' });
      return;
    }
    res.setHeader('Access-Control-Allow-Origin', origin || 'null');
    res.setHeader('Vary', 'Origin');
    res.setHeader('Access-Control-Allow-Methods', 'GET, POST, OPTIONS');
    res.setHeader('Access-Control-Allow-Headers', 'Content-Type, X-Proxy-Token');

    if (req.method === 'OPTIONS') {
      res.writeHead(204);
      res.end();
      return;
    }

    if (req.method === 'GET' && req.url === '/health') {
      sendJson(res, 200, { ok: true, authRequired: !!token, port: PORT });
      return;
    }

    if (req.method !== 'POST' || req.url !== '/proxy') {
      sendJson(res, 404, { error: 'Use POST /proxy or GET /health' });
      return;
    }

    if (token && req.headers['x-proxy-token'] !== token) {
      sendJson(res, 401, { status: 401, body: 'Unauthorized: invalid X-Proxy-Token' });
      return;
    }

    const reqChunks = [];
    let reqBytes = 0;
    let aborted = false;

    req.on('data', (chunk) => {
      reqBytes += chunk.length;
      if (reqBytes > MAX_BYTES) {
        aborted = true;
        sendJson(res, 413, { status: 413, body: 'Request payload exceeds 10 MiB limit' });
        req.destroy();
        return;
      }
      reqChunks.push(chunk);
    });

    req.on('end', async () => {
      if (aborted) return;
      try {
        const payload = JSON.parse(Buffer.concat(reqChunks).toString('utf8'));
        const info = await validateAndPinTargetUrl(payload.url);
        const method = String(payload.method || 'POST').toUpperCase();
        const client = info.target.protocol === 'https:' ? https : http;
        const headers = Object.assign({ 'Accept-Encoding': 'gzip, deflate' }, payload.headers || {});
        const proxyUrl = getUpstreamProxyUrl(info.target.protocol, info.isLocal);

        const reqOpts = {
          method,
          headers,
          timeout: UPSTREAM_TIMEOUT_MS
        };

        if (proxyUrl && info.target.protocol === 'https:') {
          const tunnelSocket = await openTunnelViaProxy(proxyUrl, info.host, info.port, UPSTREAM_TIMEOUT_MS);
          reqOpts.socket = tunnelSocket;
          reqOpts.servername = info.host;
          reqOpts.agent = false;
        } else {
          // Pin validated IP directly to eliminate TOCTOU DNS rebinding
          reqOpts.lookup = (_h, _o, cb) => cb(null, info.pinnedIp, info.pinnedFamily);
          if (info.target.protocol === 'https:') reqOpts.servername = info.host;
        }

        const upstream = client.request(info.target, reqOpts, (upRes) => {
          const upChunks = [];
          let upBytes = 0;
          upRes.on('data', (c) => {
            upBytes += c.length;
            if (upBytes > MAX_BYTES) {
              upRes.destroy();
              sendJson(res, 502, { status: 502, body: 'Upstream response exceeds 10 MiB limit' });
              return;
            }
            upChunks.push(c);
          });
          upRes.on('error', (err) => {
            sendJson(res, 502, { status: 502, body: err.message });
          });
          upRes.on('end', () => {
            try {
              const rawBuf = Buffer.concat(upChunks);
              const decoded = decodeCompressedBuffer(rawBuf, upRes.headers['content-encoding']);
              sendJson(res, 200, {
                status: upRes.statusCode,
                body: decoded.toString('utf8'),
                retryAfterMs: parseRetryAfterMs(upRes.headers['retry-after'])
              });
            } catch (e) {
              sendJson(res, 502, { status: 502, body: 'Failed to decode response: ' + e.message });
            }
          });
        });

        res.on('close', () => {
          if (!res.writableEnded) upstream.destroy();
        });
        upstream.on('timeout', () => {
          upstream.destroy(new Error('Upstream request timed out'));
        });
        upstream.on('error', (err) => {
          sendJson(res, 502, { status: 502, body: err.message });
        });

        if (payload.body && method !== 'GET' && method !== 'HEAD') {
          upstream.write(String(payload.body), 'utf8');
        }
        upstream.end();
      } catch (err) {
        const msg = (err && err.message) || String(err);
        const code = msg.startsWith('Blocked') ? 403 : 400;
        sendJson(res, code, { status: code, body: msg });
      }
    });
  });
}

// Run as CLI entrypoint when invoked directly
const isMain = process.argv[1] && import.meta.url.endsWith(process.argv[1].replace(/\\/g, '/').split('/').pop());
if (isMain) {
  const server = createProxyServer();
  server.on('error', (err) => {
    if (err.code === 'EADDRINUSE') {
      console.error(`[DocTranslator CORS Proxy] Port ${PORT} is already in use. Set PORT=<port> or stop the existing proxy.`);
    } else {
      console.error('[DocTranslator CORS Proxy] Server error:', err.message);
    }
    process.exit(1);
  });
  server.listen(PORT, '127.0.0.1', () => {
    console.log(`[DocTranslator CORS Proxy] Listening on http://127.0.0.1:${PORT}/proxy (health: /health)`);
    if (PROXY_TOKEN) console.log('[DocTranslator CORS Proxy] X-Proxy-Token auth enabled.');
  });
}
