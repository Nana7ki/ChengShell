(() => {
  const list = document.getElementById('plugins')
  if (!list) return
  const status = document.createElement('div')
  status.setAttribute('role', 'status')
  status.style.cssText = 'overflow-wrap:anywhere;margin:10px 0;color:var(--cs-text)'
  list.after(status)
  window.chengShell.on('pluginErrors', ids => {
    status.hidden = !ids.length
    status.replaceChildren(...ids.map(id => {
      const line = document.createElement('p')
      line.textContent = id + ' · 加载失败，检查清单、入口或脚本后重载'
      return line
    }))
  })
})()
