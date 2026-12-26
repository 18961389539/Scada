#!/usr/bin/env node
import {
  constants, createHash, createPrivateKey, createPublicKey, generateKeyPairSync, sign, verify
} from 'node:crypto'
import { deflateRawSync } from 'node:zlib'
import { existsSync, mkdirSync, readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { basename, dirname, join, resolve } from 'node:path'

const MAX_MANIFEST_BYTES = 512 * 1024
const ALLOWED_FILES = new Set(['manifest.json', 'manifest.sig', 'README.md', 'LICENSE'])

function usage() {
  console.log(`HMI component package signer

Generate a development key pair (RSA 3072):
  node tools/hmi-components/sign-component-package.mjs --generate-key \\
    --private-key <private.pem> --public-key <public.pem> [--force]

Sign and package a directory:
  node tools/hmi-components/sign-component-package.mjs --dir <component-dir> \\
    --private-key <private.pem> --output <component.zip> [--public-key <public.pem>]

The RSA-SHA256 PKCS#1 v1.5 signature is written to manifest.sig as Base64.
Allowed package files: manifest.json, manifest.sig, README.md, LICENSE.`)
}

function parseArgs(argv) {
  const args = { _: [] }
  for (let index = 0; index < argv.length; index++) {
    const token = argv[index]
    if (!token.startsWith('--')) { args._.push(token); continue }
    const key = token.slice(2)
    const next = argv[index + 1]
    if (next != null && !next.startsWith('--')) { args[key] = next; index++ }
    else args[key] = true
  }
  return args
}

const args = parseArgs(process.argv.slice(2))
if (args.help) { usage(); process.exit(0) }

function ensureParent(file) {
  mkdirSync(dirname(resolve(file)), { recursive: true })
}

function generateKeyPair() {
  const privatePath = typeof args['private-key'] === 'string' ? args['private-key'] : ''
  const publicPath = typeof args['public-key'] === 'string' ? args['public-key'] : ''
  if (!privatePath || !publicPath) throw new Error('--generate-key requires --private-key and --public-key')
  if (!args.force && (existsSync(privatePath) || existsSync(publicPath))) {
    throw new Error('key file already exists; pass --force to overwrite')
  }
  const pair = generateKeyPairSync('rsa', {
    modulusLength: 3072,
    publicKeyEncoding: { type: 'spki', format: 'pem' },
    privateKeyEncoding: { type: 'pkcs8', format: 'pem' }
  })
  ensureParent(privatePath); ensureParent(publicPath)
  writeFileSync(privatePath, pair.privateKey, { encoding: 'utf8', mode: 0o600 })
  writeFileSync(publicPath, pair.publicKey, 'utf8')
  console.log(JSON.stringify({ generated: true, privateKey: resolve(privatePath), publicKey: resolve(publicPath), modulusBits: 3072 }, null, 2))
}

const crcTable = (() => {
  const table = new Uint32Array(256)
  for (let n = 0; n < 256; n++) {
    let c = n
    for (let k = 0; k < 8; k++) c = (c & 1) ? 0xedb88320 ^ (c >>> 1) : c >>> 1
    table[n] = c >>> 0
  }
  return table
})()

function crc32(buffer) {
  let crc = 0xffffffff
  for (const byte of buffer) crc = crcTable[(crc ^ byte) & 0xff] ^ (crc >>> 8)
  return (crc ^ 0xffffffff) >>> 0
}

function dosDateTime(date = new Date()) {
  const year = Math.max(1980, date.getFullYear())
  return {
    time: ((date.getHours() & 0x1f) << 11) | ((date.getMinutes() & 0x3f) << 5) | ((date.getSeconds() >> 1) & 0x1f),
    date: (((year - 1980) & 0x7f) << 9) | (((date.getMonth() + 1) & 0x0f) << 5) | (date.getDate() & 0x1f)
  }
}

// Minimal portable ZIP writer (deflate method 8) so the tool does not depend on platform zip binaries.
function buildZip(entries) {
  const stamp = dosDateTime()
  const localParts = [], centralParts = []
  let offset = 0
  for (const entry of entries) {
    const name = Buffer.from(entry.name.replace(/\\/g, '/'), 'utf8')
    const data = entry.data
    const compressed = deflateRawSync(data, { level: 9 })
    const checksum = crc32(data)
    const local = Buffer.alloc(30)
    local.writeUInt32LE(0x04034b50, 0)
    local.writeUInt16LE(20, 4)
    local.writeUInt16LE(0, 6)
    local.writeUInt16LE(8, 8)
    local.writeUInt16LE(stamp.time, 10)
    local.writeUInt16LE(stamp.date, 12)
    local.writeUInt32LE(checksum, 14)
    local.writeUInt32LE(compressed.length, 18)
    local.writeUInt32LE(data.length, 22)
    local.writeUInt16LE(name.length, 26)
    local.writeUInt16LE(0, 28)
    localParts.push(local, name, compressed)

    const central = Buffer.alloc(46)
    central.writeUInt32LE(0x02014b50, 0)
    central.writeUInt16LE(20, 4)
    central.writeUInt16LE(20, 6)
    central.writeUInt16LE(0, 8)
    central.writeUInt16LE(8, 10)
    central.writeUInt16LE(stamp.time, 12)
    central.writeUInt16LE(stamp.date, 14)
    central.writeUInt32LE(checksum, 16)
    central.writeUInt32LE(compressed.length, 20)
    central.writeUInt32LE(data.length, 24)
    central.writeUInt16LE(name.length, 28)
    central.writeUInt16LE(0, 30)
    central.writeUInt16LE(0, 32)
    central.writeUInt16LE(0, 34)
    central.writeUInt16LE(0, 36)
    central.writeUInt32LE(0, 38)
    central.writeUInt32LE(offset, 42)
    centralParts.push(central, name)
    offset += local.length + name.length + compressed.length
  }
  const centralSize = centralParts.reduce((sum, part) => sum + part.length, 0)
  const end = Buffer.alloc(22)
  end.writeUInt32LE(0x06054b50, 0)
  end.writeUInt16LE(0, 4)
  end.writeUInt16LE(0, 6)
  end.writeUInt16LE(entries.length, 8)
  end.writeUInt16LE(entries.length, 10)
  end.writeUInt32LE(centralSize, 12)
  end.writeUInt32LE(offset, 16)
  end.writeUInt16LE(0, 20)
  return Buffer.concat([...localParts, ...centralParts, end])
}

function signPackage() {
  const directory = typeof args.dir === 'string' ? resolve(args.dir) : ''
  const privatePath = typeof args['private-key'] === 'string' ? resolve(args['private-key']) : ''
  if (!directory || !privatePath) throw new Error('--dir and --private-key are required')
  if (!existsSync(directory)) throw new Error(`component directory does not exist: ${directory}`)
  if (!existsSync(privatePath)) throw new Error(`private key does not exist: ${privatePath}`)

  const manifestPath = join(directory, 'manifest.json')
  if (!existsSync(manifestPath)) throw new Error('component directory must contain manifest.json')
  const manifestBytes = readFileSync(manifestPath)
  if (manifestBytes.length === 0 || manifestBytes.length > MAX_MANIFEST_BYTES) throw new Error('manifest.json is empty or exceeds 512 KB')
  const manifest = JSON.parse(manifestBytes.toString('utf8'))
  if (manifest.packageKind !== 'hmi-component') throw new Error('manifest.packageKind must be hmi-component')

  const privateKey = createPrivateKey(readFileSync(privatePath, 'utf8'))
  if (privateKey.asymmetricKeyType !== 'rsa' || (privateKey.asymmetricKeyDetails?.modulusLength ?? 0) < 2048) {
    throw new Error('signing key must be RSA with at least 2048 bits')
  }
  const publicKeyPem = createPublicKey(privateKey).export({ type: 'spki', format: 'pem' })
  const signature = sign('sha256', manifestBytes, { key: privateKey, padding: constants.RSA_PKCS1_PADDING })
  if (!verify('sha256', manifestBytes, { key: publicKeyPem, padding: constants.RSA_PKCS1_PADDING }, signature)) {
    throw new Error('signature self-verification failed')
  }
  const signatureText = `${signature.toString('base64')}\n`
  writeFileSync(join(directory, 'manifest.sig'), signatureText, 'utf8')
  if (typeof args['public-key'] === 'string') {
    const publicPath = resolve(args['public-key'])
    ensureParent(publicPath)
    writeFileSync(publicPath, publicKeyPem, 'utf8')
  }

  for (const entry of readdirSync(directory, { withFileTypes: true })) {
    if (entry.isDirectory() || !ALLOWED_FILES.has(entry.name)) {
      throw new Error(`unsupported package entry: ${entry.name}`)
    }
  }
  const ordered = ['manifest.json', 'manifest.sig', 'README.md', 'LICENSE']
    .filter(name => existsSync(join(directory, name)))
    .map(name => ({ name, data: readFileSync(join(directory, name)) }))
  const zip = buildZip(ordered)
  const outputPath = resolve(typeof args.output === 'string'
    ? args.output
    : join(directory, '..', `${basename(directory)}.zip`))
  ensureParent(outputPath)
  writeFileSync(outputPath, zip)
  console.log(JSON.stringify({
    signed: true,
    component: manifest.id,
    version: manifest.version,
    manifestSha256: createHash('sha256').update(manifestBytes).digest('hex'),
    output: outputPath,
    bytes: zip.length
  }, null, 2))
}

try {
  if (args['generate-key']) generateKeyPair()
  else signPackage()
} catch (error) {
  console.error(`[hmi-component-signer] ${error instanceof Error ? error.message : String(error)}`)
  process.exit(1)
}
