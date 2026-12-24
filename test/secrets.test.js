'use strict';
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const {
  getSecrets,
  writeSecrets,
  clearSecretCache,
  setSecretHooks,
  publicMeta,
  parseGatewayEnv,
  SecretStoreError,
} = require('../server/secrets');

const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-secrets-'));

function identity(buf) {
  return Buffer.isBuffer(buf) ? buf : Buffer.from(buf);
}

test('parseGatewayEnv: 名称=key，逗号分隔，忽略空段', () => {
  const keys = parseGatewayEnv('主号=sk-aaa, 备用=sk-bbb');
  assert.equal(keys.length, 2);
  assert.equal(keys[0].name, '主号');
  assert.equal(keys[0].key, 'sk-aaa');
  assert.equal(keys[1].name, '备用');
  assert.equal(keys[1].key, 'sk-bbb');
  assert.equal(parseGatewayEnv('').length, 0);
  assert.equal(parseGatewayEnv('nope').length, 0);
});

test('明文密钥文件默认拒绝，磁盘包装也不含明文', async () => {
  const file = path.join(dir, 'plain.json');
  const plain = { v: 1, alg: 'plain', blob: Buffer.from(JSON.stringify({
    cursorSessionToken: 'sess-PLAIN',
    gatewayKeys: [],
  })).toString('base64') };
  fs.writeFileSync(file, JSON.stringify(plain));
  clearSecretCache();
  await assert.rejects(() => getSecrets({ filePath: file, force: true }), (err) => {
    assert.ok(err instanceof SecretStoreError);
    assert.equal(err.code, 'plain_rejected');
    return true;
  });
});

test('DPAPI 包装可往返，文件优先于环境变量，meta 不含密钥', async () => {
  const file = path.join(dir, 'dpapi.json');
  const prevToken = process.env.CURSOR_SESSION_TOKEN;
  const prevKeys = process.env.SHOKZAI_KEYS;
  process.env.CURSOR_SESSION_TOKEN = 'env-token-should-lose';
  process.env.SHOKZAI_KEYS = '环境=sk-env';
  clearSecretCache();
  await writeSecrets({
    cursorSessionToken: 'file-token-win',
    gatewayKeys: [{ id: 'g1', name: '主号', key: 'sk-file' }],
  }, { filePath: file, protect: identity });

  const onDisk = fs.readFileSync(file, 'utf8');
  assert.equal(onDisk.includes('file-token-win'), false);
  assert.equal(onDisk.includes('sk-file'), false);
  assert.match(onDisk, /"alg":"dpapi"/);

  const loaded = await getSecrets({ filePath: file, force: true, unprotect: identity });
  assert.equal(loaded.cursorSessionToken, 'file-token-win');
  assert.equal(loaded.gatewayKeys.length, 1);
  assert.equal(loaded.gatewayKeys[0].name, '主号');
  assert.equal(loaded.gatewayKeys[0].key, 'sk-file');
  assert.equal(loaded.source, 'file');
  const meta = publicMeta(loaded);
  assert.equal(meta.cursorSessionSet, true);
  assert.equal(meta.gatewayKeyCount, 1);
  assert.equal(JSON.stringify(meta).includes('sk-file'), false);
  assert.equal(JSON.stringify(meta).includes('file-token-win'), false);

  if (prevToken === undefined) delete process.env.CURSOR_SESSION_TOKEN;
  else process.env.CURSOR_SESSION_TOKEN = prevToken;
  if (prevKeys === undefined) delete process.env.SHOKZAI_KEYS;
  else process.env.SHOKZAI_KEYS = prevKeys;
  clearSecretCache();
  setSecretHooks(null);
});

test('文件里把 Cursor 会话清空后，不再回退到环境变量', async () => {
  const file = path.join(dir, 'cleared.json');
  const prevToken = process.env.CURSOR_SESSION_TOKEN;
  process.env.CURSOR_SESSION_TOKEN = 'env-should-not-return';
  clearSecretCache();
  await writeSecrets({ cursorSessionToken: '', gatewayKeys: [] }, { filePath: file, protect: identity });
  const loaded = await getSecrets({ filePath: file, force: true, unprotect: identity });
  assert.equal(loaded.source, 'file');
  assert.equal(loaded.cursorSessionToken, '');
  assert.equal(JSON.stringify(loaded).includes('env-should-not-return'), false);
  if (prevToken === undefined) delete process.env.CURSOR_SESSION_TOKEN;
  else process.env.CURSOR_SESSION_TOKEN = prevToken;
  clearSecretCache();
});

test('没有文件时用环境变量，非 Windows 不把明文写到磁盘', async () => {
  const file = path.join(dir, 'missing.json');
  const prevToken = process.env.CURSOR_SESSION_TOKEN;
  const prevKeys = process.env.SHOKZAI_KEYS;
  process.env.CURSOR_SESSION_TOKEN = 'env-only-token';
  process.env.SHOKZAI_KEYS = '迁移=sk-migrate';
  clearSecretCache();
  const loaded = await getSecrets({ filePath: file, migrate: false });
  assert.equal(loaded.source, 'env');
  assert.equal(loaded.cursorSessionToken, 'env-only-token');
  assert.equal(loaded.gatewayKeys[0].key, 'sk-migrate');
  assert.equal(fs.existsSync(file), false);

  if (prevToken === undefined) delete process.env.CURSOR_SESSION_TOKEN;
  else process.env.CURSOR_SESSION_TOKEN = prevToken;
  if (prevKeys === undefined) delete process.env.SHOKZAI_KEYS;
  else process.env.SHOKZAI_KEYS = prevKeys;
  clearSecretCache();
});

test('DPAPI 读瞬时失败时回退上一次成功值，不让花费和网关一起变空', async () => {
  const file = path.join(dir, 'flaky.json');
  clearSecretCache();
  await writeSecrets({
    cursorSessionToken: 'flaky-token',
    gatewayKeys: [{ id: 'g', name: '主号', key: 'sk-flaky' }],
  }, { filePath: file, protect: identity });

  const first = await getSecrets({ filePath: file, force: true, unprotect: identity });
  assert.equal(first.cursorSessionToken, 'flaky-token');

  // 模拟 DPAPI / PowerShell 偶发失败。
  const boom = () => { throw new Error('dpapi glitch'); };
  const fallback = await getSecrets({ filePath: file, force: true, unprotect: boom });
  assert.equal(fallback.cursorSessionToken, 'flaky-token', '应回退到内存里的上一次成功值');
  assert.equal(fallback.gatewayKeys[0].key, 'sk-flaky');
  assert.equal(fallback.stale, true);

  clearSecretCache();
  setSecretHooks(null);
  // 冷启动且没有缓存时，失败必须如实报错（不能假装读到了）。
  await assert.rejects(
    () => getSecrets({ filePath: file, force: true, unprotect: boom }),
    (err) => {
      assert.ok(err instanceof SecretStoreError);
      return true;
    },
  );
  clearSecretCache();
});

test('显式迁移会写成 DPAPI 包装而不是明文', async () => {
  const file = path.join(dir, 'migrated.json');
  const prevToken = process.env.CURSOR_SESSION_TOKEN;
  process.env.CURSOR_SESSION_TOKEN = 'migrate-me';
  delete process.env.SHOKZAI_KEYS;
  delete process.env.GATEWAY_KEYS;
  clearSecretCache();
  const loaded = await getSecrets({
    filePath: file,
    migrate: true,
    protect: identity,
  });
  assert.equal(loaded.cursorSessionToken, 'migrate-me');
  assert.equal(loaded.source, 'file');
  const onDisk = fs.readFileSync(file, 'utf8');
  assert.equal(onDisk.includes('migrate-me'), false);
  assert.match(onDisk, /"alg":"dpapi"/);
  if (prevToken === undefined) delete process.env.CURSOR_SESSION_TOKEN;
  else process.env.CURSOR_SESSION_TOKEN = prevToken;
  clearSecretCache();
});
