const KB = 1024
const MB = 1024 * 1024
const GB = 1024 * 1024 * 1024

export function fmtBytes(bytes, digits = 1) {
  const v = Number(bytes) || 0
  const abs = Math.abs(v)
  if (abs >= GB) return (v / GB).toFixed(digits) + ' GB'
  if (abs >= MB) return (v / MB).toFixed(abs >= 100 * MB ? 0 : digits) + ' MB'
  if (abs >= KB) return (v / KB).toFixed(0) + ' KB'
  return Math.round(v) + ' B'
}

export function fmtDelta(bytes) {
  const v = Number(bytes) || 0
  if (Math.abs(v) < MB) return (v >= 0 ? '+' : '-') + fmtBytes(Math.abs(v), 1)
  return (v >= 0 ? '+' : '-') + fmtBytes(Math.abs(v), 0)
}

export function fmtPct(ratio, digits = 0) {
  return ((Number(ratio) || 0) * 100).toFixed(digits) + '%'
}

export function pad2(n) {
  return n < 10 ? '0' + n : '' + n
}

function sameDay(a, b) {
  return a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate()
}

export function fmtWhen(ts) {
  const d = new Date(Number(ts) || 0)
  const now = new Date()
  const hm = pad2(d.getHours()) + ':' + pad2(d.getMinutes())
  if (sameDay(d, now)) return '今天 ' + hm
  const y = new Date(now.getTime() - 86400000)
  if (sameDay(d, y)) return '昨天 ' + hm
  return pad2(d.getMonth() + 1) + '-' + pad2(d.getDate()) + ' ' + hm
}

export function fmtSeconds(seconds) {
  const s = Number(seconds) || 0
  return (s >= 10 ? s.toFixed(0) : s.toFixed(1)) + ' 秒'
}

export function fmtSpeed(bytesPerSec) {
  return fmtBytes(Math.abs(Number(bytesPerSec) || 0), 1) + '/s'
}

// "3 天 4 小时" / "4 小时 12 分" / "12 分 5 秒" / "8 秒"
export function fmtUptime(seconds) {
  let s = Math.max(0, Math.floor(Number(seconds) || 0))
  const d = Math.floor(s / 86400); s -= d * 86400
  const h = Math.floor(s / 3600); s -= h * 3600
  const m = Math.floor(s / 60); s -= m * 60
  if (d > 0) return d + ' 天 ' + h + ' 小时'
  if (h > 0) return h + ' 小时 ' + m + ' 分'
  if (m > 0) return m + ' 分 ' + s + ' 秒'
  return s + ' 秒'
}

// Seconds -> "HH:MM:SS" (hours may exceed 24 for long countdowns).
export function fmtHms(totalSeconds) {
  let s = Math.max(0, Math.round(Number(totalSeconds) || 0))
  const h = Math.floor(s / 3600); s -= h * 3600
  const m = Math.floor(s / 60); s -= m * 60
  return pad2(h) + ':' + pad2(m) + ':' + pad2(s)
}

// Milliseconds timestamp -> local "HH:mm".
export function fmtClock(ms) {
  const d = new Date(Number(ms) || 0)
  return pad2(d.getHours()) + ':' + pad2(d.getMinutes())
}
