'use strict';
// 本机密钥：Cursor 会话 + 多个公司网关 key。
// 磁盘格式与桌面壳 SecretStore 一致（LocalAppData/WorkflowBoard/secrets.json）：
//   { "v": 1, "alg": "dpapi", "blob": "<base64>" }
// blob 是 Windows DPAPI CurrentUser（无额外熵）加密后的 UTF-8 JSON：
//   { "cursorSessionToken": "...", "gatewayKeys": [{ "id", "name", "key" }] }
// 明文只活在进程内存。响应、日志、命令行参数都不许出现密钥。
// 没有文件时读环境变量（首次迁移）。Windows 上会写成 DPAPI 文件；其它平台只在内存里用，不落明文。
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const crypto = require('node:crypto');
const { spawn } = require('node:child_process');

const ALG_DPAPI = 'dpapi';
const ALG_PLAIN = 'plain';
const MAX_BLOB_CHARS = 256 * 1024;

class SecretStoreError extends Error {
  constructor(message, code = 'secrets_unreadable') {
    super(message);
    this.name = 'SecretStoreError';
    this.code = code;
    this.status = 503;
  }
}

// 测试可替换加解密。生产路径不设置。
let hooks = { protect: null, unprotect: null };

function setSecretHooks(next) {
  hooks = {
    protect: next && next.protect ? next.protect : null,
    unprotect: next && next.unprotect ? next.unprotect : null,
  };
  clearSecretCache();
}

function secretsPath() {
  if (process.env.WORKFLOW_BOARD_SECRETS_PATH) return process.env.WORKFLOW_BOARD_SECRETS_PATH;
  const base = process.env.LOCALAPPDATA
    || (process.platform === 'win32'
      ? path.join(os.homedir(), 'AppData', 'Local')
      : path.join(os.homedir(), '.local', 'share'));
  return path.join(base, 'WorkflowBoard', 'secrets.json');
}

function allowPlain() {
  return String(process.env.WORKFLOW_BOARD_SECRETS_ALLOW_PLAIN || '') === '1';
}

function stableId(name, key) {
  return `k${crypto.createHash('sha256').update(`${name}\0${key}`).digest('hex').slice(0, 12)}`;
}

function parseGatewayEnv(raw) {
  const text = String(raw || '').trim();
  if (!text) return [];
  const keys = [];
  for (const part of text.split(',')) {
    const piece = part.trim();
    if (!piece) continue;
    const eq = piece.indexOf('=');
    if (eq <= 0) continue;
    const name = piece.slice(0, eq).trim();
    const key = piece.slice(eq + 1).trim();
    if (!name || !key || /[\r\n]/.test(key)) continue;
    keys.push({ id: stableId(name, key), name, key });
  }
  return keys;
}

function readEnvSecrets() {
  return {
    cursorSessionToken: String(process.env.CURSOR_SESSION_TOKEN || '').trim(),
    gatewayKeys: parseGatewayEnv(process.env.SHOKZAI_KEYS || process.env.GATEWAY_KEYS || ''),
    source: 'env',
  };
}

function normalizeStored(obj) {
  const token = String(obj?.cursorSessionToken || obj?.cursor_session_token || '').trim();
  const list = Array.isArray(obj?.gatewayKeys)
    ? obj.gatewayKeys
    : (Array.isArray(obj?.gateway_keys) ? obj.gateway_keys : []);
  const gatewayKeys = [];
  for (const item of list) {
    if (!item || typeof item !== 'object') continue;
    const key = String(item.key || '').trim();
    const name = String(item.name || '').trim();
    if (!key || /[\r\n]/.test(key)) continue;
    const id = String(item.id || '').trim() || stableId(name || '网关', key);
    gatewayKeys.push({ id, name: name || '网关', key });
  }
  return { cursorSessionToken: token, gatewayKeys, source: 'file' };
}

function publicMeta(secrets) {
  const keys = secrets && Array.isArray(secrets.gatewayKeys) ? secrets.gatewayKeys : [];
  return {
    cursorSessionSet: Boolean(secrets && secrets.cursorSessionToken),
    gatewayKeyCount: keys.length,
  };
}

// 拉起 powershell.exe 做 DPAPI 是这里唯一的慢路径：冷启动 1.5–10s（杀软/首启更久）。
// 超时必须明显大于实测抖动，否则一次慢启动就把花费与网关**一起**打成不可用。
const DPAPI_TIMEOUT_MS = 30000;

function runPowerShell(script, stdinText, { timeoutMs = DPAPI_TIMEOUT_MS } = {}) {
  return new Promise((resolve, reject) => {
    const encoded = Buffer.from(script, 'utf16le').toString('base64');
    const child = spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-EncodedCommand', encoded], {
      windowsHide: true,
      stdio: ['pipe', 'pipe', 'pipe'],
    });
    const out = [];
    let settled = false;
    const fail = () => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      reject(new SecretStoreError('本机密钥无法读取'));
    };
    const timer = setTimeout(() => {
      try { child.kill(); } catch { /* 进程已经退出 */ }
      fail();
    }, timeoutMs);
    child.stdout.on('data', (chunk) => out.push(chunk));
    child.stderr.on('data', () => {});
    child.on('error', fail);
    child.on('close', (code) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      if (code !== 0) {
        reject(new SecretStoreError('本机密钥无法读取'));
        return;
      }
      resolve(Buffer.concat(out));
    });
    child.stdin.end(stdinText);
  });
}

// DPAPI 解密的偶发失败（杀软拦截、powerhell 冷启动被杀、句柄抢锁）几乎总是瞬时的，
// 重试一次就能成功。这里做有限重试，避免把瞬时抖动放大成「两个圆环都 —」。
const DPAPI_ATTEMPTS = 3;

// 同一份 blob 的并发解密合并成一次（health / spend / gateway 会同时来要密钥）。
const dpapiInflight = new Map();

function withDpapiRetry(cacheKey, run) {
  if (cacheKey && dpapiInflight.has(cacheKey)) return dpapiInflight.get(cacheKey);
  const attempt = async () => {
    let lastErr;
    for (let i = 0; i < DPAPI_ATTEMPTS; i += 1) {
      try {
        // eslint-disable-next-line no-await-in-loop
        return await run();
      } catch (err) {
        lastErr = err;
        // eslint-disable-next-line no-await-in-loop
        if (i < DPAPI_ATTEMPTS - 1) await new Promise((r) => setTimeout(r, 150 * (i + 1)));
      }
    }
    throw lastErr;
  };
  const promise = attempt().finally(() => {
    if (cacheKey && dpapiInflight.get(cacheKey) === promise) dpapiInflight.delete(cacheKey);
  });
  if (cacheKey) dpapiInflight.set(cacheKey, promise);
  return promise;
}

const UNPROTECT_SCRIPT = `
$ErrorActionPreference = 'Stop'
$b64 = [Console]::In.ReadToEnd().Trim()
if ([string]::IsNullOrWhiteSpace($b64)) { throw 'empty' }
$bytes = [Convert]::FromBase64String($b64)
Add-Type -AssemblyName System.Security
$plain = [System.Security.Cryptography.ProtectedData]::Unprotect($bytes, $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
[Console]::Out.Write([System.Text.Encoding]::UTF8.GetString($plain))
`;

const PROTECT_SCRIPT = `
$ErrorActionPreference = 'Stop'
$plain = [Console]::In.ReadToEnd()
$bytes = [System.Text.Encoding]::UTF8.GetBytes($plain)
Add-Type -AssemblyName System.Security
$prot = [System.Security.Cryptography.ProtectedData]::Protect($bytes, $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
[Console]::Out.Write([Convert]::ToBase64String($prot))
`;

function dpapiUnprotect(blob) {
  if (process.platform !== 'win32') return Promise.reject(new SecretStoreError('本机密钥无法读取'));
  const b64 = Buffer.isBuffer(blob) ? blob.toString('base64') : String(blob);
  return withDpapiRetry(`unprotect:${crypto.createHash('sha256').update(b64).digest('hex')}`,
    () => runPowerShell(UNPROTECT_SCRIPT, b64));
}

function dpapiProtect(plain) {
  if (process.platform !== 'win32') return Promise.reject(new SecretStoreError('本机密钥无法写入'));
  const text = Buffer.isBuffer(plain) ? plain.toString('utf8') : String(plain);
  // 写路径不合并（每次内容不同），但同样重试，避免保存密钥时偶发失败。
  return withDpapiRetry(null,
    () => runPowerShell(PROTECT_SCRIPT, text).then((buf) => Buffer.from(String(buf).trim(), 'base64')));
}

async function readSecretsFile(file, opts) {
  let text;
  try {
    text = fs.readFileSync(file, 'utf8');
  } catch {
    throw new SecretStoreError('本机密钥无法读取');
  }
  if (text.length > MAX_BLOB_CHARS) throw new SecretStoreError('本机密钥无法读取');
  let wrapper;
  try {
    wrapper = JSON.parse(text);
  } catch {
    throw new SecretStoreError('本机密钥无法读取');
  }
  const alg = wrapper && wrapper.alg;
  const blobText = wrapper && typeof wrapper.blob === 'string' ? wrapper.blob : '';
  if (!blobText || blobText.length > MAX_BLOB_CHARS) throw new SecretStoreError('本机密钥无法读取');
  let plain;
  if (alg === ALG_DPAPI) {
    const unprotect = opts.unprotect || hooks.unprotect || dpapiUnprotect;
    try {
      plain = await unprotect(Buffer.from(blobText, 'base64'));
    } catch {
      throw new SecretStoreError('本机密钥无法读取');
    }
  } else if (alg === ALG_PLAIN && (opts.allowPlain || allowPlain())) {
    plain = Buffer.from(blobText, 'base64');
  } else {
    throw new SecretStoreError('本机密钥无法读取', 'plain_rejected');
  }
  const raw = Buffer.isBuffer(plain) ? plain.toString('utf8') : String(plain);
  let json;
  try {
    json = JSON.parse(raw);
  } catch {
    throw new SecretStoreError('本机密钥无法读取');
  }
  return normalizeStored(json);
}

async function writeSecrets(secrets, opts = {}) {
  const file = opts.filePath || secretsPath();
  const normalized = normalizeStored(secrets);
  const inner = JSON.stringify({
    cursorSessionToken: normalized.cursorSessionToken,
    gatewayKeys: normalized.gatewayKeys,
  });
  const alg = opts.alg === ALG_PLAIN && (opts.allowPlain || allowPlain()) ? ALG_PLAIN : ALG_DPAPI;
  const protect = alg === ALG_PLAIN
    ? async (buf) => buf
    : (opts.protect || hooks.protect || dpapiProtect);
  let protectedBytes;
  try {
    protectedBytes = await protect(Buffer.from(inner, 'utf8'));
  } catch (err) {
    if (err instanceof SecretStoreError) throw err;
    throw new SecretStoreError('本机密钥无法写入');
  }
  const blob = Buffer.isBuffer(protectedBytes) ? protectedBytes : Buffer.from(protectedBytes);
  const wrapper = JSON.stringify({ v: 1, alg, blob: blob.toString('base64') });
  fs.mkdirSync(path.dirname(file), { recursive: true });
  const tmp = `${file}.tmp`;
  fs.writeFileSync(tmp, wrapper);
  fs.renameSync(tmp, file);
  clearSecretCache();
  return normalized;
}

let memory = null;
let inflight = null;

function clearSecretCache() {
  memory = null;
  inflight = null;
}

async function maybeMigrate(file, opts) {
  const fromEnv = readEnvSecrets();
  const has = Boolean(fromEnv.cursorSessionToken) || fromEnv.gatewayKeys.length > 0;
  const allow = opts.migrate === true || (opts.migrate !== false && process.platform === 'win32');
  if (!has || !allow) return fromEnv;
  try {
    const written = await writeSecrets(fromEnv, { ...opts, filePath: file });
    const st = fs.statSync(file);
    const value = { ...written, source: 'file' };
    memory = { path: file, mtimeMs: st.mtimeMs, value };
    return value;
  } catch {
    return fromEnv;
  }
}

async function getSecrets(opts = {}) {
  if (opts.snapshot) return normalizeStored(opts.snapshot);
  const file = opts.filePath || secretsPath();
  let st = null;
  try {
    st = fs.statSync(file);
  } catch {
    st = null;
  }
  if (!st) return maybeMigrate(file, opts);
  if (!opts.force && memory && memory.path === file && memory.mtimeMs === st.mtimeMs) return memory.value;
  if (!opts.force && inflight && inflight.path === file && inflight.mtimeMs === st.mtimeMs) return inflight.promise;
  const promise = readSecretsFile(file, opts).then((value) => {
    memory = { path: file, mtimeMs: st.mtimeMs, value };
    return value;
  }).catch((err) => {
    // 上一次成功读到的值仍然有效（明文只在内存里，文件没变就还是那把 key）。
    // DPAPI / PowerShell 的瞬时抖动不该让花费和网关同时变成不可用。
    if (memory && memory.path === file && memory.value) return { ...memory.value, stale: true };
    throw err;
  });
  inflight = { path: file, mtimeMs: st.mtimeMs, promise };
  try {
    return await promise;
  } finally {
    if (inflight && inflight.promise === promise) inflight = null;
  }
}

module.exports = {
  SecretStoreError,
  secretsPath,
  getSecrets,
  writeSecrets,
  clearSecretCache,
  setSecretHooks,
  publicMeta,
  parseGatewayEnv,
  readEnvSecrets,
  normalizeStored,
  stableId,
};
