const $ = s => document.querySelector(s)
const stage = $('#stage'), grid = $('#grid'), detail = $('#detail')
const updated = $('#updated'), refreshBtn = $('#refresh')
const tones = { gemini: '#8ea8ff', gpt: '#39d98a', minimax: '#ff8ec6', deepseek: '#56c2ff' }
const labels = { gemini: 'Gemini', gpt: 'ChatGPT', minimax: 'MiniMax', deepseek: 'DeepSeek' }
const shortLabels = { gemini: 'Gemini', gpt: 'GPT', minimax: 'MiniMax', deepseek: 'DeepSeek' }
const order = ['gemini', 'gpt', 'minimax', 'deepseek']
const origins = [['0%', '0%'], ['100%', '0%'], ['0%', '100%'], ['100%', '100%']]

let currentItems = []
let activeId = null
let hoverOpenTimer, hoverCloseTimer, timeout

function formatPrimary(p) {
  if (!p) return '—'
  if (p.unit === '¥') return '¥' + p.value
  return p.value + (p.unit || '')
}

function formatMeta(item) {
  if (item.state === 'error') return ['查询异常', '请稍后重试']
  if (item.state === 'loading') return ['等待同步…', '']
  const details = (item.details || []).filter(d => d?.label && d.value != null)
  const reset = item.renewal || details.find(d => d.label === '重置')?.value
  const bits = details.filter(d => d.label !== '重置').map(d => d.label + ' ' + d.value)
  if (reset) return [
    bits.slice(0, 2).join(' · ') || '已连接',
    (item.id === 'gemini' ? '周刷新 ' : '重置 ') + reset
  ]
  return [bits[0] || item.plan || '已连接', bits[1] || '']
}

function percentRatio(value) {
  if (typeof value !== 'string') return null
  const m = value.trim().match(/^(\d+(?:\.\d+)?)%$/)
  if (!m) return null
  const num = Number(m[1])
  return Number.isFinite(num) ? Math.max(0, Math.min(1, num / 100)) : null
}

function clearHoverTimers() {
  clearTimeout(hoverOpenTimer)
  clearTimeout(hoverCloseTimer)
}

function setOrigin(index) {
  const [ox, oy] = origins[index] || ['50%', '50%']
  detail.style.setProperty('--ox', ox)
  detail.style.setProperty('--oy', oy)
}

function renderDetail(item, index) {
  if (!item) return
  setOrigin(index)
  const measured = Number.isFinite(item.progress) && item.state !== 'error'
  const low = measured && item.progress <= 0.2
  detail.className = item.state === 'error' ? 'err' : low ? 'warn' : ''
  if (tones[item.id]) detail.style.setProperty('--brand', tones[item.id])
  else detail.style.removeProperty('--brand')

  const title = labels[item.id] || item.name || item.plan || item.id
  const details = (item.details || []).filter(d => d?.label && d.value != null)
  const reset = item.renewal || details.find(d => d.label === '重置')?.value
  const rows = details.filter(d => d.label !== '重置')

  const top = document.createElement('div')
  top.className = 'd-top'
  const idBox = document.createElement('div')
  idBox.className = 'd-id'
  const dot = document.createElement('span')
  dot.className = 'dot'
  const name = document.createElement('span')
  name.className = 'd-name'
  name.textContent = title
  const plan = document.createElement('span')
  plan.className = 'd-plan'
  plan.textContent = item.plan && item.plan !== title ? item.plan : ''
  idBox.append(dot, name, plan)

  const back = document.createElement('button')
  back.type = 'button'
  back.className = 'd-back'
  back.title = '返回总览'
  back.innerHTML = '<svg viewBox="0 0 16 16" aria-hidden="true"><rect x="2" y="2" width="4.8" height="4.8" rx="1.2"/><rect x="9.2" y="2" width="4.8" height="4.8" rx="1.2"/><rect x="2" y="9.2" width="4.8" height="4.8" rx="1.2"/><rect x="9.2" y="9.2" width="4.8" height="4.8" rx="1.2"/></svg><span>总览</span>'
  back.onclick = () => closeDetail(true)
  top.append(idBox, back)

  const hero = document.createElement('div')
  hero.className = 'd-hero'
  const primary = document.createElement('div')
  primary.className = 'd-primary'
  const val = document.createElement('div')
  val.className = 'd-val'
  val.textContent = item.state === 'error' ? '异常' : formatPrimary(item.primary)
  const label = document.createElement('span')
  label.className = 'd-label'
  label.textContent = item.state === 'error' ? (item.message || '查询异常')
    : item.state === 'loading' ? '等待同步…'
    : (item.primary?.label || (measured ? '当前剩余' : '当前可用'))
  primary.append(val, label)

  const resetBadge = document.createElement('span')
  resetBadge.className = 'd-reset'
  if (reset) resetBadge.textContent = (item.id === 'gemini' ? '周刷新 ' : '重置 ') + reset
  else if (item.state === 'ok') resetBadge.textContent = '已连接'
  hero.append(primary, resetBadge)

  const bar = document.createElement('div')
  bar.className = 'd-bar'
  bar.hidden = !measured
  const fill = document.createElement('i')
  if (measured) fill.style.transform = 'scaleX(' + Math.max(0, Math.min(1, item.progress)) + ')'
  bar.append(fill)

  const list = document.createElement('div')
  const nonPercentPair = rows.length === 2 && rows.every(r => percentRatio(String(r.value)) == null)
  list.className = 'd-rows' + (nonPercentPair ? ' pair' : '')

  if (item.state === 'error') {
    const metric = document.createElement('div')
    metric.className = 'd-metric'
    metric.innerHTML = '<div class="d-metric-row"><span class="d-metric-k">状态说明</span><span class="d-metric-v">点右上角刷新重试</span></div>'
    list.append(metric)
  } else if (!rows.length) {
    const metric = document.createElement('div')
    metric.className = 'd-metric'
    const row = document.createElement('div')
    row.className = 'd-metric-row'
    const k = document.createElement('span')
    k.className = 'd-metric-k'
    k.textContent = '连接状态'
    const v = document.createElement('span')
    v.className = 'd-metric-v'
    v.textContent = item.state === 'loading' ? '同步中…' : '正常'
    row.append(k, v)
    metric.append(row)
    list.append(metric)
  } else {
    for (const r of rows.slice(0, 3)) {
      const metric = document.createElement('div')
      metric.className = 'd-metric'
      const row = document.createElement('div')
      row.className = 'd-metric-row'
      const k = document.createElement('span')
      k.className = 'd-metric-k'
      k.textContent = r.label
      const v = document.createElement('span')
      v.className = 'd-metric-v'
      v.textContent = String(r.value)
      row.append(k, v)
      metric.append(row)
      const ratio = percentRatio(String(r.value))
      if (ratio != null) {
        const sub = document.createElement('div')
        sub.className = 'd-subbar'
        const sf = document.createElement('i')
        sf.style.transform = 'scaleX(' + ratio + ')'
        sub.append(sf)
        metric.append(sub)
      }
      list.append(metric)
    }
  }

  const tabs = document.createElement('div')
  tabs.className = 'd-tabs'
  tabs.setAttribute('role', 'tablist')
  currentItems.forEach((other, idx) => {
    const tab = document.createElement('button')
    tab.type = 'button'
    tab.className = 'd-tab'
    tab.dataset.id = other.id
    tab.setAttribute('role', 'tab')
    tab.setAttribute('aria-selected', String(other.id === item.id))
    if (tones[other.id]) tab.style.setProperty('--tab-tone', tones[other.id])
    const dotEl = document.createElement('i')
    const txt = document.createElement('span')
    txt.textContent = shortLabels[other.id] || labels[other.id] || other.name || other.id
    tab.append(dotEl, txt)
    const switchTo = () => {
      if (activeId !== other.id) openDetail(other.id, idx)
    }
    tab.onmouseenter = switchTo
    tab.onclick = switchTo
    tabs.append(tab)
  })

  detail.replaceChildren(top, hero, bar, list, tabs)
}

function openDetail(id, index) {
  clearHoverTimers()
  const idx = index >= 0 ? index : currentItems.findIndex(x => x.id === id)
  if (idx < 0) return
  activeId = currentItems[idx].id
  renderDetail(currentItems[idx], idx)
  stage.classList.add('expanded')
  detail.setAttribute('aria-hidden', 'false')
}

function closeDetail(immediate = false) {
  clearHoverTimers()
  const finish = () => {
    activeId = null
    stage.classList.remove('expanded')
    detail.setAttribute('aria-hidden', 'true')
  }
  if (immediate) finish()
  else hoverCloseTimer = setTimeout(finish, 180)
}

stage.addEventListener('mouseleave', () => {
  if (activeId != null) closeDetail(false)
  else clearHoverTimers()
})
stage.addEventListener('mouseenter', () => clearTimeout(hoverCloseTimer))
window.addEventListener('keydown', e => {
  if (e.key === 'Escape' && activeId != null) closeDetail(true)
})

function render(data) {
  clearTimeout(timeout)
  refreshBtn.disabled = false
  refreshBtn.classList.remove('spin')
  const items = Array.isArray(data?.items) ? [...data.items] : []
  const rank = item => order.includes(item.id) ? order.indexOf(item.id) : order.length
  items.sort((a, b) => rank(a) - rank(b))
  currentItems = items.slice(0, 4)

  if (data?.updatedAt) {
    const d = new Date(data.updatedAt)
    const cached = Date.now() - d.getTime() > 6 * 60 * 1000
    updated.textContent = Number.isNaN(d.getTime()) ? '时间未知' :
      (cached ? '缓存 ' : '') + d.toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit', hour12: false })
    updated.title = d.toLocaleString('zh-CN')
  }
  grid.replaceChildren()
  if (!currentItems.length) {
    closeDetail(true)
    updated.textContent = ''
    updated.title = ''
    const note = document.createElement('section')
    note.className = 'card empty'
    note.textContent = data?.configured === false || !data
      ? '未接入外部额度源' : '暂无可用额度数据'
    grid.append(note)
    return
  }

  currentItems.forEach((item, index) => {
    const card = document.createElement('section')
    const measured = Number.isFinite(item.progress) && item.state !== 'error'
    const low = measured && item.progress <= 0.2
    card.className = 'card' + (item.state === 'error' ? ' err' : low ? ' warn' : '')
    card.dataset.id = item.id
    card.tabIndex = 0
    if (tones[item.id]) card.style.setProperty('--brand', tones[item.id])
    const title = labels[item.id] || item.name || item.plan || item.id
    const head = document.createElement('div')
    head.className = 'head'
    const name = document.createElement('span')
    name.className = 'name'
    name.textContent = title
    const dot = document.createElement('span')
    dot.className = 'dot'
    head.append(name, dot)
    const val = document.createElement('div')
    val.className = 'val'
    val.textContent = item.state === 'error' ? '异常' : formatPrimary(item.primary)
    const bar = document.createElement('div')
    bar.className = 'bar'
    const fill = document.createElement('i')
    // A currency balance has no denominator. Never imply it is 100% full.
    bar.hidden = !measured
    if (measured) fill.style.transform = 'scaleX(' + Math.max(0, Math.min(1, item.progress)) + ')'
    bar.append(fill)
    const meta = document.createElement('div')
    meta.className = 'meta'
    for (const text of formatMeta(item)) {
      const line = document.createElement('span')
      line.textContent = text
      meta.append(line)
    }
    val.title = val.textContent
    card.onmouseenter = () => {
      clearHoverTimers()
      hoverOpenTimer = setTimeout(() => openDetail(item.id, index), 85)
    }
    card.onmouseleave = () => clearTimeout(hoverOpenTimer)
    card.onclick = () => openDetail(item.id, index)
    card.onkeydown = e => {
      if (e.key === 'Enter' || e.key === ' ') {
        e.preventDefault()
        openDetail(item.id, index)
      }
    }
    card.append(head, val, bar, meta)
    grid.append(card)
  })

  if (activeId != null) {
    const idx = currentItems.findIndex(x => x.id === activeId)
    if (idx >= 0) renderDetail(currentItems[idx], idx)
    else closeDetail(true)
  }
}

refreshBtn.onclick = () => {
  refreshBtn.classList.add('spin')
  updated.textContent = '刷新中…'
  window.chengWidget?.request('quota:refresh')
  refreshBtn.disabled = true
  timeout = setTimeout(() => {
    refreshBtn.classList.remove('spin')
    refreshBtn.disabled = false
    updated.textContent = '未更新，点此重试'
  }, 12000)
}

window.addEventListener('cs-quota', ({ detail: payload }) => render(payload))
render(null)
