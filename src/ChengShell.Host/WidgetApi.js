(() => {
  const host = 'https://chengshell.local'
  const post = (type, value) => parent.postMessage({ type, value }, host)
  const fault = () => post('fault')
  window.addEventListener('error', fault, true)
  window.addEventListener('unhandledrejection', fault)
  window.addEventListener('message', event => {
    if (event.source !== parent || event.origin !== host) return
    const { type, value } = event.data
    if (type === 'theme') {
      const root = document.documentElement
      root.dataset.mode = value.mode
      root.style.colorScheme = value.mode
      for (const [key, token] of Object.entries(value.tokens)) root.style.setProperty(key, token)
    } else if (type === 'metrics') {
      window.dispatchEvent(new CustomEvent('cs-metrics', { detail: value }))
    } else if (type === 'quota') {
      window.dispatchEvent(new CustomEvent('cs-quota', { detail: value }))
    }
  })
  const bridge = Object.freeze({ request: action => post('action', action) })
  Object.defineProperty(window, 'chengWidget', { value: bridge })
  Object.defineProperty(window, 'chengShell', { value: bridge })
  window.addEventListener('load', () => post('ready'), { once: true })
})()
