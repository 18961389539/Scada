const DB_NAME = 'scada-login-remember'
const STORE_NAME = 'keys'
const KEY_ID = 'default'
export const REMEMBERED_LOGIN_KEY = 'scada_remembered_login'

interface RememberedRecord {
  userName: string
  iv: string
  ciphertext: string
}

function bytesToBase64(value: Uint8Array): string {
  let binary = ''
  for (const byte of value) binary += String.fromCharCode(byte)
  return btoa(binary)
}

function base64ToBytes(value: string): Uint8Array {
  const binary = atob(value)
  const bytes = new Uint8Array(binary.length)
  for (let index = 0; index < binary.length; index++) bytes[index] = binary.charCodeAt(index)
  return bytes
}

function requestResult<T>(request: IDBRequest<T>): Promise<T> {
  return new Promise((resolve, reject) => {
    request.onsuccess = () => resolve(request.result)
    request.onerror = () => reject(request.error)
  })
}

function openKeyDb(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open(DB_NAME, 1)
    request.onupgradeneeded = () => {
      if (!request.result.objectStoreNames.contains(STORE_NAME)) request.result.createObjectStore(STORE_NAME)
    }
    request.onsuccess = () => resolve(request.result)
    request.onerror = () => reject(request.error)
  })
}

async function getKey(create: boolean): Promise<CryptoKey | null> {
  if (typeof indexedDB === 'undefined' || !globalThis.crypto?.subtle) return null
  const db = await openKeyDb()
  try {
    const existing = await requestResult(db.transaction(STORE_NAME, 'readonly').objectStore(STORE_NAME).get(KEY_ID))
    if (existing) return existing as CryptoKey
    if (!create) return null
    const key = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt'])
    await new Promise<void>((resolve, reject) => {
      const transaction = db.transaction(STORE_NAME, 'readwrite')
      transaction.objectStore(STORE_NAME).put(key, KEY_ID)
      transaction.oncomplete = () => resolve()
      transaction.onerror = () => reject(transaction.error)
      transaction.onabort = () => reject(transaction.error)
    })
    return key
  } finally {
    db.close()
  }
}

export function clearRememberedLogin(): void {
  localStorage.removeItem(REMEMBERED_LOGIN_KEY)
}

export function hasRememberedLogin(): boolean {
  return localStorage.getItem(REMEMBERED_LOGIN_KEY) !== null
}

export async function saveRememberedLogin(userName: string, password: string): Promise<void> {
  try {
    const key = await getKey(true)
    if (!key) return
    const iv = crypto.getRandomValues(new Uint8Array(12))
    const ciphertext = await crypto.subtle.encrypt({ name: 'AES-GCM', iv }, key, new TextEncoder().encode(password))
    const record: RememberedRecord = {
      userName,
      iv: bytesToBase64(iv),
      ciphertext: bytesToBase64(new Uint8Array(ciphertext))
    }
    localStorage.setItem(REMEMBERED_LOGIN_KEY, JSON.stringify(record))
  } catch {
    clearRememberedLogin()
  }
}

export async function loadRememberedLogin(): Promise<{ userName: string; password: string } | null> {
  const raw = localStorage.getItem(REMEMBERED_LOGIN_KEY)
  if (!raw) return null
  try {
    const record = JSON.parse(raw) as Partial<RememberedRecord>
    if (!record.userName || !record.iv || !record.ciphertext) {
      clearRememberedLogin()
      return null
    }
    const key = await getKey(false)
    if (!key) {
      clearRememberedLogin()
      return null
    }
    const plain = await crypto.subtle.decrypt(
      { name: 'AES-GCM', iv: base64ToBytes(record.iv) },
      key,
      base64ToBytes(record.ciphertext)
    )
    return { userName: record.userName, password: new TextDecoder().decode(plain) }
  } catch {
    clearRememberedLogin()
    return null
  }
}

export async function updateRememberedLoginPassword(userName: string, password: string): Promise<void> {
  const raw = localStorage.getItem(REMEMBERED_LOGIN_KEY)
  if (!raw) return
  try {
    const record = JSON.parse(raw) as Partial<RememberedRecord>
    if (record.userName !== userName) return
  } catch {
    clearRememberedLogin()
    return
  }
  await saveRememberedLogin(userName, password)
}