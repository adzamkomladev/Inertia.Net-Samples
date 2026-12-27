import { readPublic, removePublic, savedPublic } from '@inertia-dotnet/client/pwa'

const list = document.querySelector('ul')!
const status = document.querySelector('[role=status]')!
const home = document.querySelector('main')!
const article = document.querySelector('article')!
const back = document.querySelector('button')!
const heading = article.querySelector('h2')!
const message = 'Could not open device storage. Allow site data in your browser and try again.'
let previous: HTMLButtonElement | undefined

function showList() {
  home.hidden = false
  article.hidden = true
  previous?.focus()
}

back.onclick = showList
document.addEventListener('keydown', (e) => {
  if (e.key === 'Escape' && !article.hidden) showList()
})

async function render() {
  const saved = (await savedPublic('/')).reverse()
  status.textContent = saved.length
    ? 'Prices reflect the day you saved each item. Check current prices and stock online.'
    : 'No specs saved yet. Open a product online and choose Save specs.'
  list.replaceChildren()
  for (const item of saved) {
    const path = new URL(item.url).pathname
    const text = await readPublic('/', path)
    if (!text) continue
    const [title, details, ...body] = text.split('\n')
    const row = document.createElement('li')
    const open = document.createElement('button')
    const remove = document.createElement('button')
    const date = new Date(item.saved).toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' })
    open.textContent = title
    const meta = document.createElement('small')
    meta.textContent = details + ' · Saved ' + date
    open.append(meta)
    open.onclick = () => {
      previous = open
      heading.textContent = title
      article.querySelector('small')!.textContent = meta.textContent
      article.querySelector('p')!.textContent = body.join('\n').trim()
      home.hidden = true
      article.hidden = false
      heading.focus()
      window.scrollTo(0, 0)
    }
    remove.textContent = 'Remove'
    remove.setAttribute('aria-label', 'Remove ' + title)
    remove.onclick = async () => {
      try {
        await removePublic('/', path)
        await render()
        ;(list.querySelector('button') ?? document.querySelector('h1')!).focus()
      } catch {
        status.textContent = message
      }
    }
    row.append(open, remove)
    list.append(row)
  }
}

render().catch(() => {
  status.textContent = message
})
