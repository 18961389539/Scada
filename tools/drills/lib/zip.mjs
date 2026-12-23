// 最小 ZIP 读写实现（仅支持 store/deflate，无 ZIP64），用于演示归档离线校验与测试夹具构造。
// 读取时按中央目录解析并在内存中校验 CRC，不落盘、不依赖外部 ZIP 工具，避免路径穿越与解压炸弹。
import { deflateRawSync, inflateRawSync } from 'node:zlib'
import { createHash } from 'node:crypto'

const CRC_TABLE = (() => {
  const table = new Uint32Array(256)
  for (let n = 0; n < 256; n++) {
    let c = n
    for (let k = 0; k < 8; k++) c = (c & 1) ? (0xedb88320 ^ (c >>> 1)) : (c >>> 1)
    table[n] = c >>> 0
  }
  return table
})()

export function crc32(bytes) {
  let c = 0xffffffff
  for (let i = 0; i < bytes.length; i++) c = CRC_TABLE[(c ^ bytes[i]) & 0xff] ^ (c >>> 8)
  return (c ^ 0xffffffff) >>> 0
}

export function sha256Hex(bytes) {
  return createHash('sha256').update(bytes).digest('hex')
}

const EOCD_SIGNATURE = 0x06054b50
const CENTRAL_SIGNATURE = 0x02014b50
const LOCAL_SIGNATURE = 0x04034b50
const MAX_ENTRIES = 10000
const DEFAULT_MAX_ENTRY_BYTES = 64 * 1024 * 1024
const DEFAULT_MAX_TOTAL_BYTES = 256 * 1024 * 1024

/**
 * 解析 ZIP 为条目数组（保持中央目录顺序），逐条校验边界、大小与 CRC。
 * @param {Buffer} buffer
 * @param {{maxEntryBytes?: number, maxTotalBytes?: number}} [options]
 */
export function readZip(buffer, options = {}) {
  if (!Buffer.isBuffer(buffer) || buffer.length < 22) throw new Error('不是有效的 ZIP 文件（长度不足）')
  const maxEntry = options.maxEntryBytes ?? DEFAULT_MAX_ENTRY_BYTES
  const maxTotal = options.maxTotalBytes ?? DEFAULT_MAX_TOTAL_BYTES
  let eocd = -1
  const lowest = Math.max(0, buffer.length - 22 - 0xffff)
  for (let i = buffer.length - 22; i >= lowest; i--) {
    if (buffer.readUInt32LE(i) === EOCD_SIGNATURE) { eocd = i; break }
  }
  if (eocd < 0) throw new Error('不是有效的 ZIP 文件（缺少中央目录结束记录）')
  const disk = buffer.readUInt16LE(eocd + 4)
  const cdDisk = buffer.readUInt16LE(eocd + 6)
  const totalEntries = buffer.readUInt16LE(eocd + 10)
  const cdSize = buffer.readUInt32LE(eocd + 12)
  const cdOffset = buffer.readUInt32LE(eocd + 16)
  if (disk !== 0 || cdDisk !== 0) throw new Error('不支持分卷 ZIP')
  if (totalEntries === 0xffff || cdSize === 0xffffffff || cdOffset === 0xffffffff) throw new Error('不支持 ZIP64 归档')
  if (totalEntries > MAX_ENTRIES) throw new Error(`ZIP 条目过多（${totalEntries}）`)
  if (cdOffset + cdSize > buffer.length) throw new Error('ZIP 中央目录越界')

  const entries = []
  let totalBytes = 0
  let p = cdOffset
  for (let index = 0; index < totalEntries; index++) {
    if (p + 46 > buffer.length || buffer.readUInt32LE(p) !== CENTRAL_SIGNATURE) throw new Error(`中央目录第 ${index + 1} 条目损坏`)
    const flags = buffer.readUInt16LE(p + 8)
    const method = buffer.readUInt16LE(p + 10)
    const crc = buffer.readUInt32LE(p + 16)
    const compSize = buffer.readUInt32LE(p + 20)
    const uncompSize = buffer.readUInt32LE(p + 24)
    const nameLen = buffer.readUInt16LE(p + 28)
    const extraLen = buffer.readUInt16LE(p + 30)
    const commentLen = buffer.readUInt16LE(p + 32)
    const localOffset = buffer.readUInt32LE(p + 42)
    if (compSize === 0xffffffff || uncompSize === 0xffffffff || localOffset === 0xffffffff) throw new Error('不支持 ZIP64 条目')
    if (p + 46 + nameLen + extraLen + commentLen > buffer.length) throw new Error(`中央目录条目 ${index + 1} 越界`)
    const name = buffer.toString('utf8', p + 46, p + 46 + nameLen)
    p += 46 + nameLen + extraLen + commentLen

    if (localOffset + 30 > buffer.length || buffer.readUInt32LE(localOffset) !== LOCAL_SIGNATURE) throw new Error(`条目 ${name} 的本地头损坏`)
    const localNameLen = buffer.readUInt16LE(localOffset + 26)
    const localExtraLen = buffer.readUInt16LE(localOffset + 28)
    const dataStart = localOffset + 30 + localNameLen + localExtraLen
    const dataEnd = dataStart + compSize
    if (dataEnd > buffer.length) throw new Error(`条目 ${name} 数据越界`)
    if (uncompSize > maxEntry) throw new Error(`条目 ${name} 解压后超过单文件上限`)
    totalBytes += uncompSize
    if (totalBytes > maxTotal) throw new Error('ZIP 解压总量超过上限')

    const compressed = buffer.subarray(dataStart, dataEnd)
    let data
    if (method === 0) data = Buffer.from(compressed)
    else if (method === 8) {
      try { data = inflateRawSync(compressed, { maxOutputLength: maxEntry }) }
      catch (error) { throw new Error(`条目 ${name} 解压失败：${error.message}`) }
    } else throw new Error(`条目 ${name} 使用了不支持的压缩方式 ${method}`)
    if (data.length !== uncompSize) throw new Error(`条目 ${name} 解压长度不一致`)
    if (crc32(data) !== crc) throw new Error(`条目 ${name} CRC 校验失败`)
    entries.push({ name, data, method, flags })
  }
  return entries
}

/**
 * 构造 ZIP（deflate 压缩、UTF-8 标记），供测试夹具与演练脚本使用。
 * @param {Array<{name: string, data: Buffer | string}> | Map<string, Buffer | string>} input
 * @param {{compress?: boolean}} [options]
 */
export function createZip(input, options = {}) {
  const list = input instanceof Map
    ? [...input.entries()].map(([name, data]) => ({ name, data }))
    : input
  const compress = options.compress !== false
  const localParts = []
  const centralParts = []
  let offset = 0
  const now = new Date()
  const dosTime = ((now.getHours() & 0x1f) << 11) | ((now.getMinutes() & 0x3f) << 5) | ((now.getSeconds() >> 1) & 0x1f)
  const dosDate = (((now.getFullYear() - 1980) & 0x7f) << 9) | (((now.getMonth() + 1) & 0x0f) << 5) | (now.getDate() & 0x1f)
  for (const item of list) {
    const name = String(item.name)
    const nameBytes = Buffer.from(name, 'utf8')
    const data = Buffer.isBuffer(item.data) ? item.data : Buffer.from(String(item.data), 'utf8')
    const crc = crc32(data)
    const useDeflate = compress && data.length > 0
    const payload = useDeflate ? deflateRawSync(data) : data
    const method = useDeflate ? 8 : 0
    const flags = 0x0800
    const local = Buffer.alloc(30)
    local.writeUInt32LE(LOCAL_SIGNATURE, 0)
    local.writeUInt16LE(20, 4)
    local.writeUInt16LE(flags, 6)
    local.writeUInt16LE(method, 8)
    local.writeUInt16LE(dosTime, 10)
    local.writeUInt16LE(dosDate, 12)
    local.writeUInt32LE(crc, 14)
    local.writeUInt32LE(payload.length, 18)
    local.writeUInt32LE(data.length, 22)
    local.writeUInt16LE(nameBytes.length, 26)
    local.writeUInt16LE(0, 28)
    localParts.push(local, nameBytes, payload)

    const central = Buffer.alloc(46)
    central.writeUInt32LE(CENTRAL_SIGNATURE, 0)
    central.writeUInt16LE(20, 4)
    central.writeUInt16LE(20, 6)
    central.writeUInt16LE(flags, 8)
    central.writeUInt16LE(method, 10)
    central.writeUInt16LE(dosTime, 12)
    central.writeUInt16LE(dosDate, 14)
    central.writeUInt32LE(crc, 16)
    central.writeUInt32LE(payload.length, 20)
    central.writeUInt32LE(data.length, 24)
    central.writeUInt16LE(nameBytes.length, 28)
    central.writeUInt16LE(0, 30)
    central.writeUInt16LE(0, 32)
    central.writeUInt16LE(0, 34)
    central.writeUInt16LE(0, 36)
    central.writeUInt32LE(0, 38)
    central.writeUInt32LE(offset, 42)
    centralParts.push(central, nameBytes)
    offset += 30 + nameBytes.length + payload.length
  }
  const centralSize = centralParts.reduce((sum, part) => sum + part.length, 0)
  const eocd = Buffer.alloc(22)
  eocd.writeUInt32LE(EOCD_SIGNATURE, 0)
  eocd.writeUInt16LE(0, 4)
  eocd.writeUInt16LE(0, 6)
  eocd.writeUInt16LE(list.length, 8)
  eocd.writeUInt16LE(list.length, 10)
  eocd.writeUInt32LE(centralSize, 12)
  eocd.writeUInt32LE(offset, 16)
  eocd.writeUInt16LE(0, 20)
  return Buffer.concat([...localParts, ...centralParts, eocd])
}
