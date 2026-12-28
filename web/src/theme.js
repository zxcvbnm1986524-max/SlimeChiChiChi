// Wallpaper palette that follows the Windows desktop wallpaper and accent colour.
//
// The window is frosted milky white ("透明白"): the host lays a near-white acrylic tint behind
// the page (or, without acrylic, a near-white gradient mixed from the wallpaper colours), and
// the page adds only a thin white veil plus soft pastel colour pools derived from the wallpaper.
// Text across the interface is dark ink, so the page reads as bright frosted glass no matter how
// dark the desktop wallpaper is. Pool positions and sizes never change, so the glass surfaces
// keep sampling the same geometry and only re-sample when the theme event arrives.

const FALLBACK = [74, 122, 255] // #4A7AFF, the same fallback the host uses
const SLIME = [176, 202, 253] // #B0CAFD
const WHITE = [255, 255, 255]

const POOL_GEOM = [
  { left: 644, top: -290, width: 880, height: 700 },
  { left: -160, top: -160, width: 620, height: 540 },
  { left: 160, top: 442, width: 1080, height: 740 },
  { left: 756, top: 396, width: 760, height: 640 },
  { left: 10, top: -194, width: 620, height: 400 },
  { left: -105, top: 560, width: 540, height: 420 },
  { left: 570, top: 220, width: 620, height: 440 }
]

// [colour, inner alpha, mid alpha, mid stop %]
const DARK_POOLS = [
  [null, 0.62, 0.26, 46],
  ['soft', 0.44, 0.15, 50],
  [[106, 86, 255], 0.5, 0.2, 48],
  [[30, 196, 182], 0.5, 0.17, 48],
  [[232, 100, 178], 0.36, 0.1, 52],
  [[250, 190, 110], 0.34, 0.1, 52],
  [[84, 96, 246], 0.26, 0.07, 55]
]

const LIGHT_POOLS = [
  [null, 0.62, 0.26, 46],
  ['soft', 0.5, 0.2, 50],
  [[128, 110, 255], 0.5, 0.2, 48],
  [[46, 210, 196], 0.5, 0.17, 48],
  [[240, 124, 194], 0.4, 0.12, 52],
  [[252, 200, 130], 0.4, 0.12, 52],
  [[104, 118, 252], 0.3, 0.08, 55]
]

// Wallpaper-driven pools: [palette key, inner alpha, mid alpha, mid stop %]
const WALL_POOLS = [
  ['accent', 0.56, 0.24, 46],
  ['cool', 0.44, 0.15, 50],
  ['secondary', 0.46, 0.18, 48],
  ['soft', 0.3, 0.11, 48],
  ['extra', 0.42, 0.13, 52],
  ['light', 0.28, 0.09, 52],
  ['blend', 0.28, 0.08, 55]
]

// How much of the pool strength survives on the milky backdrop. Pastel washes only: enough for
// the glass engine to sample brand / wallpaper hues, never enough to darken the white base.
const LIVE_POOL_K = 0.82
const FALLBACK_POOL_K = 0.5
const FIXED_POOL_K = 0.55

export function parseHex(hex) {
  let h = String(hex == null ? '' : hex).trim().replace(/^#/, '')
  if (h.length === 3) h = h[0] + h[0] + h[1] + h[1] + h[2] + h[2]
  if (!/^[0-9a-fA-F]{6}$/.test(h)) return null
  return [parseInt(h.slice(0, 2), 16), parseInt(h.slice(2, 4), 16), parseInt(h.slice(4, 6), 16)]
}

function mix(a, b, t) {
  return [
    Math.round(a[0] + (b[0] - a[0]) * t),
    Math.round(a[1] + (b[1] - a[1]) * t),
    Math.round(a[2] + (b[2] - a[2]) * t)
  ]
}

function hex(c) {
  const h = (v) => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0')
  return '#' + h(c[0]) + h(c[1]) + h(c[2])
}

function rgba(c, a) {
  return 'rgba(' + c[0] + ',' + c[1] + ',' + c[2] + ',' + (Math.round(a * 1000) / 1000) + ')'
}

// True when a colour carries enough hue to lead the pools (black / grey / white accents do not).
function chromatic(c) {
  if (!c) return false
  const mx = Math.max(c[0], c[1], c[2])
  const mn = Math.min(c[0], c[1], c[2])
  if (mx <= 0) return false
  return (mx - mn) / mx >= 0.28 && mx / 255 >= 0.22
}

function parseWall(w) {
  if (!w || typeof w !== 'object' || !w.fromWall) return null
  const base = parseHex(w.base)
  if (!base) return null
  const colors = (Array.isArray(w.colors) ? w.colors : []).map(parseHex).filter(Boolean).slice(0, 5)
  const bg = parseHex(w.bg) || mix(base, [0, 0, 0], 0.5)
  return { base, bg, colors }
}

function poolStyle(def, color) {
  return 'radial-gradient(closest-side, ' + rgba(color, def[1]) + ' 0%, ' + rgba(color, def[2]) + ' ' + def[3] + '%, ' + rgba(color, 0) + ' 100%)'
}

export function accentColors(accent) {
  const base = parseHex(accent) || FALLBACK
  return { accent: base, soft: mix(base, SLIME, 0.35) }
}

// A compact signature so the store can tell whether anything visible changed.
export function themeKey(t) {
  if (!t || typeof t !== 'object') return ''
  const w = t.wall && typeof t.wall === 'object' && t.wall.fromWall
    ? [t.wall.base || '', t.wall.bg || ''].concat(Array.isArray(t.wall.colors) ? t.wall.colors : []).join(',')
    : ''
  return (t.light ? '1' : '0') + '|' + (typeof t.accent === 'string' ? t.accent.toUpperCase() : '') + '|' + (t.fromSystem ? '1' : '0') + '|' + (t.live ? 'L' : '') + '|' + w
}

// Painted backdrop without a wallpaper: a milky slime-tinted white with soft brand pastels.
function fixedPalette(light, accent) {
  const soft = mix(accent, SLIME, 0.35)
  const pools = LIGHT_POOLS.map((def, i) => {
    const color = def[0] === null ? accent : def[0] === 'soft' ? soft : def[0]
    const g = POOL_GEOM[i]
    const k = FIXED_POOL_K
    return {
      left: g.left + 'px',
      top: g.top + 'px',
      width: g.width + 'px',
      height: g.height + 'px',
      background: poolStyle([color, def[1] * k, def[2] * k, def[3]], color)
    }
  })
  return {
    light: true,
    appBg: '#EEF1F8',
    base: 'linear-gradient(50deg, #FAFBFE 0%, #E8EEFA 50%, #FAFBFE 100%)',
    scrim: 'rgba(255,255,255,.14)',
    vignette: 'radial-gradient(125% 95% at 56% 44%, transparent 52%, rgba(36, 56, 108, .12) 100%)',
    pools
  }
}

function wallColors(wall, accent) {
  const base = wall.base
  const bg = wall.bg
  const c = wall.colors
  const secondary = c[1] || mix(accent, [255, 205, 140], 0.55)
  const soft = c[2] || mix(base, [255, 255, 255], 0.55)
  const extra = c[3] || mix(secondary, base, 0.4)
  // A cool slate pool mixed from the base and the slime blue keeps the brand's cool / warm
  // balance even when the wallpaper itself is monochrome.
  const cool = mix(base, SLIME, 0.52)
  return {
    accent,
    cool,
    secondary,
    soft,
    extra,
    light: mix(accent, soft, 0.55),
    blend: mix(accent, cool, 0.5)
  }
}

function wallPools(palette, k) {
  return WALL_POOLS.map((def, i) => {
    const g = POOL_GEOM[i]
    const veil = [def[0], def[1] * k, def[2] * k, def[3]]
    return {
      left: g.left + 'px',
      top: g.top + 'px',
      width: g.width + 'px',
      height: g.height + 'px',
      background: poolStyle(veil, palette[def[0]])
    }
  })
}

// Fallback backdrop (no acrylic): a near-white gradient mixed from the wallpaper palette, so the
// window still reads as translucent white while keeping a hint of the wallpaper's hues.
function wallPalette(light, wall, accent) {
  const palette = wallColors(wall, accent)
  const edge = mix(wall.bg, WHITE, 0.9)
  const mid = mix(mix(wall.base, accent, 0.2), WHITE, 0.88)
  return {
    light: true,
    appBg: hex(edge),
    base: 'linear-gradient(50deg, ' + hex(edge) + ' 0%, ' + hex(mid) + ' 50%, ' + hex(edge) + ' 100%)',
    scrim: 'rgba(255,255,255,.14)',
    vignette: 'radial-gradient(125% 95% at 56% 44%, transparent 52%, rgba(36, 56, 108, .12) 100%)',
    pools: wallPools(palette, FALLBACK_POOL_K)
  }
}

// Live backdrop: Windows paints the window with acrylic using a near-white tint (see
// WebShellForm.ApplyAcrylic), so the real desktop wallpaper stays visible and blurred behind the
// page. The DOM keeps only a thin white veil and pastel pools so the glass engine still has
// wallpaper / brand colour to sample without ever darkening the milky surface.
function livePalette(light, wall, accent) {
  const palette = wall ? wallColors(wall, accent) : { accent, soft: mix(accent, SLIME, 0.35), cool: mix(accent, SLIME, 0.5), secondary: accent, extra: accent, light: accent, blend: accent }
  return {
    live: true,
    light: true,
    // A thin pale-blue veil: it lets the acrylic show through while giving the glass engine a
    // pastel base to refract (ancestor colour = sample fill, see style.css live block).
    appBg: 'rgba(226,236,255,.34)',
    base: 'linear-gradient(52deg, rgba(255,255,255,.2) 0%, rgba(255,255,255,.08) 50%, rgba(255,255,255,.22) 100%)',
    scrim: 'rgba(255,255,255,0)',
    vignette: 'radial-gradient(125% 95% at 56% 44%, transparent 54%, rgba(36, 56, 108, .1) 100%)',
    pools: wallPools(palette, LIVE_POOL_K)
  }
}

export function wallpaperPalette(sys) {
  const light = !!(sys && sys.light)
  const sysAccent = parseHex(sys && sys.accent)
  const wall = parseWall(sys && sys.wall)
  const accent = wall ? (chromatic(sysAccent) ? sysAccent : (wall.colors[0] || FALLBACK)) : (chromatic(sysAccent) ? sysAccent : FALLBACK)
  if (sys && sys.live) return livePalette(light, wall, accent)
  if (wall) return wallPalette(light, wall, accent)
  return fixedPalette(light, accent)
}
