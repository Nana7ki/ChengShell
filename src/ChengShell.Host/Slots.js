// Runs only in the trusted desktop document, after the built-in card renderer.
(() => {
  const { on, send } = window.chengShell
  const main = document.querySelector('main')
  let plugins = [], config, metrics, quota, generation
  const frames = new Map()
  const enabled = p => config?.plugins && !config.disabled.includes(p.id)
  const publish = (frame, type, value) => frame.contentWindow?.postMessage({ type, value }, '*')
  function theme(frame) {
    const root = document.documentElement
    const tokens = {}
    for (const key of root.style) if (key.startsWith('--cs-')) tokens[key] = root.style.getPropertyValue(key)
    publish(frame, 'theme', { mode: root.dataset.mode, tokens })
  }
  function fail(frame, plugin) {
    if (!frames.delete(frame)) return
    const error = document.createElement('span')
    error.textContent = plugin.name + ' · 组件加载失败，请检查入口或脚本'
    error.style.cssText = 'display:block;padding:20px'
    frame.replaceWith(error)
    send('widgetFault', { id: plugin.id, generation })
  }
  function mount(el, plugin) {
    const frame = document.createElement('iframe')
    frame.title = plugin.name
    frame.sandbox = 'allow-scripts'
    frame.referrerPolicy = 'no-referrer'
    frame.src = plugin.customHtmlUrl
    frame.style.cssText = 'display:block;border:0;width:100%;height:100%;background:transparent'
    const grip = document.createElement('div')
    grip.className = 'grip'
    grip.hidden = !!config?.widgetsLocked
    grip.title = '拖动组件'
    grip.style.cssText = 'position:absolute;inset:0 0 auto;height:13px;cursor:move'
    el.style.padding = '0'
    frames.set(frame, plugin)
    el.replaceChildren(frame, grip)
    setTimeout(() => { if (frame.isConnected && !frame.dataset.ready) fail(frame, plugin) }, 8000)
  }
  window.addEventListener('message', event => {
    if (event.origin !== 'null' || !event.data) return
    for (const [frame, plugin] of frames) {
      if (!frame.isConnected || event.source !== frame.contentWindow || !enabled(plugin)) continue
      const { type, value } = event.data
      if (type === 'fault') return fail(frame, plugin)
      if (type === 'ready' && !frame.dataset.ready) {
        frame.dataset.ready = '1'
        theme(frame)
        if (metrics && plugin.permissions.includes('metrics')) publish(frame, 'metrics', metrics)
        if (quota && plugin.permissions.includes('quota')) publish(frame, 'quota', quota)
      }
      // Ignore any claimed id. Actions need a recent interaction in this frame.
      if (type === 'action' && document.activeElement === frame && navigator.userActivation.isActive &&
          typeof value === 'string' && plugin.permissions.includes(value))
        send('widgetAction', { id: plugin.id, generation, action: value })
      return
    }
  })

  function sync() {
    for (const grip of main.querySelectorAll('.grip')) grip.hidden = !!config?.widgetsLocked
    for (const frame of frames.keys()) if (!frame.isConnected) frames.delete(frame)
    const widgets = plugins.filter(p => enabled(p) && p.widget)
    main.querySelectorAll('article').forEach((el, index) => {
      const plugin = widgets[index]
      if (plugin?.customHtmlUrl && !el.childElementCount) mount(el, plugin)
    })
  }
  on('plugins', items => { plugins = items; generation = items[0]?.generation; sync() })
  on('style', ({ config: next }) => {
    config = next
    sync()
    for (const frame of frames.keys()) if (frame.dataset.ready) theme(frame)
  })
  on('material', () => {
    for (const frame of frames.keys()) if (frame.dataset.ready) theme(frame)
  })
  on('metrics', sample => {
    metrics = sample
    for (const [frame, plugin] of frames)
      if (frame.dataset.ready && plugin.permissions.includes('metrics')) publish(frame, 'metrics', sample)
  })
  on('quota', sample => {
    quota = sample
    for (const [frame, plugin] of frames)
      if (frame.dataset.ready && plugin.permissions.includes('quota')) publish(frame, 'quota', sample)
  })
  new MutationObserver(sync).observe(main, { childList: true })
  return true
})()
