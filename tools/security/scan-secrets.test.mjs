import assert from 'node:assert/strict'
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, dirname, resolve } from 'node:path'
import { spawnSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import test from 'node:test'

const here = dirname(fileURLToPath(import.meta.url))
const script = resolve(here, 'scan-secrets.mjs')

function scan(directory) {
  return spawnSync(process.execPath, [script, directory], { encoding: 'utf8' })
}

test('拒绝私钥、API Key、明文配置密钥和未脱敏 Bearer 令牌，且输出不回显完整密钥', () => {
  const root = mkdtempSync(join(tmpdir(), 'scada-secret-scan-bad-'))
  try {
    const apiKey = 'scada_' + 'a1b2c3d4'.repeat(6)
    const jwt = 'actual-production-signing-secret-0123456789abcdef'
    writeFileSync(join(root, 'site.json'), JSON.stringify({ Jwt: { Key: jwt } }))
    writeFileSync(join(root, 'log.txt'), `Authorization: Bearer ${apiKey}\n`)
    writeFileSync(join(root, 'cert.pem'), ['-----BEGIN ' + 'PRIVATE KEY-----', 'MIIEvQIBADANBgkqhkiG9w0BAQEFAASC', '-----END ' + 'PRIVATE KEY-----'].join('\n') + '\n')
    const result = scan(root)
    assert.notEqual(result.status, 0)
    assert.match(result.stderr, /configured-secret/)
    assert.match(result.stderr, /scada-api-key|bearer-token/)
    assert.match(result.stderr, /private-key/)
    assert.doesNotMatch(result.stderr, new RegExp(jwt))
    assert.doesNotMatch(result.stderr, new RegExp(apiKey))
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})

test('允许空值、环境变量引用和脱敏日志', () => {
  const root = mkdtempSync(join(tmpdir(), 'scada-secret-scan-good-'))
  try {
    writeFileSync(join(root, 'site.json'), JSON.stringify({
      Jwt: { Key: '' },
      Ha: { SharedKey: 'replace-with-a-secret-from-environment' }
    }))
    writeFileSync(join(root, 'app.env'), 'SCADA_SECRET_JWT_KEY=${JWT_KEY}\nAuthorization: Bearer ***\npassword=***\n')
    const result = scan(root)
    assert.equal(result.status, 0, result.stderr)
    assert.match(result.stdout, /通过/)
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})
