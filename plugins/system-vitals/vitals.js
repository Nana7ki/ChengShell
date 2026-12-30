const $ = selector => document.querySelector(selector)
const samples = []
function ring(id, value) {
  const available = Number.isFinite(value)
  $(id + ' strong').textContent = available ? Math.round(value) + '%' : '—'
  $(id + ' .arc').style.strokeDashoffset = available ? 100 - value : 100
}
function speed(bytes) {
  if (!Number.isFinite(bytes)) return '—'
  if (bytes >= 1048576) return (bytes / 1048576).toFixed(1) + ' MB/s'
  if (bytes >= 1024) return (bytes / 1024).toFixed(1) + ' KB/s'
  return bytes + ' B/s'
}
let stale
window.addEventListener('cs-metrics', ({ detail: sample }) => {
  clearTimeout(stale)
  ring('#cpu', sample.cpu)
  ring('#memory', sample.memory)
  $('#down output').textContent = speed(sample.down)
  $('#up output').textContent = speed(sample.up)
  const live = [sample.cpu, sample.memory, sample.up, sample.down].every(Number.isFinite)
  $('#status').textContent = live ? '实时' : '采样中'
  $('#status').classList.toggle('live', live)
  stale = setTimeout(() => {
    $('#status').classList.remove('live')
    $('#status').textContent = '采样暂停'
  }, 3500)
  if (!Number.isFinite(sample.up) || !Number.isFinite(sample.down)) return
  samples.push(sample)
  if (samples.length > 45) samples.shift()
  const max = Math.max(1, ...samples.flatMap(s => [s.up, s.down]))
  for (const [id, key] of [['#inbound', 'down'], ['#outbound', 'up']]) {
    const points = samples.map((s, i) => [308 * i / Math.max(1, samples.length - 1), 37 - 32 * s[key] / max])
    $(id).setAttribute('points', points.join(' '))
  }
})
