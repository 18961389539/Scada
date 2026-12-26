#!/usr/bin/env node
import assert from 'node:assert/strict'
import { createPublicKey, verify } from 'node:crypto'
import { cpSync, mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import { spawnSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'

const here = dirname(fileURLToPath(import.meta.url))
const repo = resolve(here, '../..')
const tool = join(here, 'sign-component-package.mjs')
const temp = mkdtempSync(join(tmpdir(), 'hmi-component-signer-'))

function run(args) {
  const result = spawnSync(process.execPath, [tool, ...args], { cwd: repo, encoding: 'utf8' })
  assert.equal(result.status, 0, `${result.stdout}\n${result.stderr}`)
  return result.stdout
}

try {
  const privateKey = join(temp, 'dev-private.pem')
  const publicKey = join(temp, 'dev-public.pem')
  run(['--generate-key', '--private-key', privateKey, '--public-key', publicKey])

  const packageDir = join(temp, 'custom-dashboard')
  cpSync(join(repo, 'samples/hmi-components/custom-dashboard'), packageDir, { recursive: true })
  const output = join(temp, 'custom-dashboard.zip')
  const stdout = run(['--dir', packageDir, '--private-key', privateKey, '--output', output])
  const result = JSON.parse(stdout)
  assert.equal(result.component, 'example.custom-dashboard')
  assert.equal(result.version, '1.0.0')

  const manifest = readFileSync(join(packageDir, 'manifest.json'))
  const signature = Buffer.from(readFileSync(join(packageDir, 'manifest.sig'), 'utf8').trim(), 'base64')
  const key = createPublicKey(readFileSync(publicKey, 'utf8'))
  assert.equal(verify('sha256', manifest, key, signature), true)

  const zip = readFileSync(output)
  assert.equal(zip.subarray(0, 4).toString('hex'), '504b0304')
  assert.ok(zip.includes(Buffer.from('manifest.json')))
  assert.ok(zip.includes(Buffer.from('manifest.sig')))
  assert.ok(!zip.includes(Buffer.from('../../')))
  console.log('hmi component signer ok')
} finally {
  rmSync(temp, { recursive: true, force: true })
}
