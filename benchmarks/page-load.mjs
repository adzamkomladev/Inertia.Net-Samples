import http from 'node:http'
import { performance } from 'node:perf_hooks'

const [base, path] = process.argv.slice(2)
if (!/^http:\/\/127\.0\.0\.1:\d+$/.test(base) || !path?.startsWith('/')) {
  throw new Error('Usage: node benchmarks/page-load.mjs http://127.0.0.1:PORT /path [--kitchen]')
}
const headers = { 'X-Inertia': 'true', 'X-Requested-With': 'XMLHttpRequest', Accept: 'text/html, application/xhtml+xml' }
if (process.argv.includes('--kitchen')) {
  const cookies = new Map()
  function collect(response) {
    for (const cookie of response.headers.getSetCookie()) {
      const pair = cookie.split(';')[0]
      cookies.set(pair.slice(0, pair.indexOf('=')), pair.slice(pair.indexOf('=') + 1))
    }
    headers.Cookie = [...cookies].map(pair => pair.join('=')).join('; ')
  }
  const login = await fetch(base + '/login', { headers: { Accept: 'text/html' } })
  collect(login)
  const html = await login.text()
  const page = JSON.parse(html.match(/<script data-page="app" type="application\/json">([\s\S]*?)<\/script>/)[1])
  const session = await fetch(base + '/login', {
    method: 'POST', redirect: 'manual',
    headers: { ...headers, 'Content-Type': 'application/json', Accept: 'application/json',
      'X-Inertia-Version': page.version, 'X-XSRF-TOKEN': decodeURIComponent(cookies.get('XSRF-TOKEN')) },
    body: JSON.stringify({ email: 'test@example.com', password: 'password', remember: true })
  })
  collect(session)
  await session.text()
  if (session.status >= 400) throw new Error('Login failed ' + session.status)
}

const document = await fetch(base + path, {
  headers: { Accept: 'text/html', Cookie: headers.Cookie ?? '' }, redirect: 'error'
})
const markup = await document.text()
if (!document.ok || !markup.includes('data-page=')) throw new Error('Invalid HTML ' + path)
const nonce = document.headers.get('content-security-policy')?.match(/'nonce-([^']+)'/)?.[1]
if (nonce && !markup.includes('nonce="' + nonce + '"')) throw new Error('CSP nonce mismatch')

const initial = JSON.parse(markup.match(/<script[^>]*data-page="app"[^>]*>([\s\S]*?)<\/script>/)[1])
if (initial.version) headers['X-Inertia-Version'] = initial.version
const probe = await fetch(base + path, { headers, redirect: 'error' })
if (!probe.ok) throw new Error(path + ' probe returned ' + probe.status)
const { component, props } = await probe.json()
if (component !== initial.component || !component || !props || component === 'Error') throw new Error('Invalid page ' + path)

function visit() {
  return new Promise((resolve, reject) => {
    const start = performance.now()
    http.get(base + path, { headers, timeout: 10000 }, res => {
      let bytes = 0
      res.on('data', chunk => { bytes += chunk.length })
      res.on('error', reject)
      res.on('end', () => {
        if (res.statusCode !== 200 || !res.headers['content-type']?.includes('application/json') || !bytes)
          reject(new Error(path + ' returned ' + res.statusCode + ' ' + res.headers.location))
        else resolve({ ms: performance.now() - start, bytes })
      })
    }).on('error', reject).on('timeout', function () { this.destroy(new Error('timeout')) })
  })
}

async function load(duration) {
  const times = []
  let bytes = 0
  const start = performance.now()
  await Promise.all(Array.from({ length: 8 }, async () => {
    while (performance.now() - start < duration) {
      const result = await visit()
      times.push(result.ms)
      bytes += result.bytes
    }
  }))
  const seconds = (performance.now() - start) / 1000
  times.sort((a, b) => a - b)
  const n = times.length
  const percentile = p => times[Math.ceil(n * p) - 1]
  return { path, component, n, seconds, rps: n / seconds, bytes: bytes / n,
    mean: times.reduce((a,b) => a+b, 0) / n, p50: percentile(.5), p95: percentile(.95), p99: percentile(.99) }
}

await load(2000)
console.log(JSON.stringify(await load(5000)))
