// Regenerates every raster logo asset from the SVGs in assets/logo/.
// Needs Node and Microsoft Edge: node scripts/render-logo.mjs
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, writeFileSync, mkdirSync, copyFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const logo = (...p) => join(root, 'assets', 'logo', ...p);
const edge = process.env.EDGE ?? 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe';

const read = (name) => readFileSync(logo(name), 'utf8');
const sources = Object.fromEntries(
  ['logo.svg', 'logo-16.svg', 'logo-20.svg', 'logo-24.svg'].map((n) => [n, read(n)]));

const icoSizes = [16, 20, 24, 32, 40, 48, 64, 256];
const icoSource = (s) => (s <= 24 ? `logo-${s}.svg` : 'logo.svg');
const jobs = {};
for (const s of icoSizes) jobs[`ico-${s}`] = [icoSource(s), s];
// Tray images; 32 px is the 16 px grid doubled so it stays pixel-exact.
for (const s of [16, 20, 24, 32]) jobs[`tray-${s}`] = [s === 32 ? 'logo-16.svg' : `logo-${s}.svg`, s];
jobs['about'] = ['logo.svg', 256];
jobs['titlebar'] = ['logo-16.svg', 32];
// Installer wizard images: opaque white, returned as raw pixels for BMP.
for (const s of [55, 110]) jobs[`wizard-${s}`] = ['logo.svg', s, 'raw'];

const html = `<!doctype html><meta charset="utf-8"><pre id="out"></pre><script>
const sources = ${JSON.stringify(sources).replace(/</g, '\\u003c')};
const jobs = ${JSON.stringify(jobs)};
(async () => {
  const out = {};
  for (const [key, [name, size, format]] of Object.entries(jobs)) {
    const svg = sources[name].replace(/width="\\d+" height="\\d+"/, 'width="' + size + '" height="' + size + '"');
    const img = new Image();
    img.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg);
    await img.decode();
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = size;
    const ctx = canvas.getContext('2d');
    if (format === 'raw') {
      ctx.fillStyle = '#FFFFFF';
      ctx.fillRect(0, 0, size, size);
    }
    ctx.drawImage(img, 0, 0, size, size);
    out[key] = format === 'raw'
      ? btoa(Array.from(ctx.getImageData(0, 0, size, size).data, (b) => String.fromCharCode(b)).join(''))
      : canvas.toDataURL('image/png').split(',')[1];
  }
  document.getElementById('out').textContent = 'BEGIN' + JSON.stringify(out) + 'END';
})();
</script>`;

const work = mkdtempSync(join(tmpdir(), 'tr-logo-'));
const page = join(work, 'render.html');
writeFileSync(page, html);
const dom = execFileSync(edge, ['--headless', '--disable-gpu', `--user-data-dir=${join(work, 'profile')}`,
  '--virtual-time-budget=5000', '--dump-dom', pathToFileURL(page).href], { maxBuffer: 64 << 20 }).toString();
const match = dom.match(/BEGIN(\{.*\})END/s);
if (!match) throw new Error('Edge did not return rendered images');
const png = Object.fromEntries(Object.entries(JSON.parse(match[1])).map(([k, v]) => [k, Buffer.from(v, 'base64')]));

function ico(sizes) {
  const header = Buffer.alloc(6 + 16 * sizes.length);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(sizes.length, 4);
  let offset = header.length;
  sizes.forEach((s, i) => {
    const at = 6 + 16 * i;
    const data = png[`ico-${s}`];
    header[at] = header[at + 1] = s % 256;
    header.writeUInt16LE(1, at + 4);
    header.writeUInt16LE(32, at + 6);
    header.writeUInt32LE(data.length, at + 8);
    header.writeUInt32LE(offset, at + 12);
    offset += data.length;
  });
  return Buffer.concat([header, ...sizes.map((s) => png[`ico-${s}`])]);
}

// 24-bit bottom-up BMP from RGBA pixels.
function bmp(rgba, size) {
  const stride = (size * 3 + 3) & ~3;
  const out = Buffer.alloc(54 + stride * size);
  out.write('BM');
  out.writeUInt32LE(out.length, 2);
  out.writeUInt32LE(54, 10);
  out.writeUInt32LE(40, 14);
  out.writeInt32LE(size, 18);
  out.writeInt32LE(size, 22);
  out.writeUInt16LE(1, 26);
  out.writeUInt16LE(24, 28);
  out.writeUInt32LE(stride * size, 34);
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const from = (y * size + x) * 4;
      const to = 54 + (size - 1 - y) * stride + x * 3;
      out[to] = rgba[from + 2];
      out[to + 1] = rgba[from + 1];
      out[to + 2] = rgba[from];
    }
  }
  return out;
}

writeFileSync(logo('TsundereRoute.ico'), ico(icoSizes));
for (const s of [55, 110]) writeFileSync(join(root, 'installer', `wizard-small-${s}.bmp`), bmp(png[`wizard-${s}`], s));
copyFileSync(logo('TsundereRoute.ico'), join(root, 'installer', 'TsundereRoute.ico'));
mkdirSync(join(root, 'scripts', 'trayicons', 'assets'), { recursive: true });
for (const s of [16, 20, 24, 32]) writeFileSync(join(root, 'scripts', 'trayicons', 'assets', `logo-${s}.png`), png[`tray-${s}`]);
// Compose the tray .ico files (logo + status dot) from those masks.
execFileSync('go', ['run', './scripts/trayicons'], { cwd: root, stdio: 'inherit' });
mkdirSync(join(root, 'ui', 'TsundereRoute.UI', 'Assets'), { recursive: true });
writeFileSync(join(root, 'ui', 'TsundereRoute.UI', 'Assets', 'Logo.png'), png['about']);
writeFileSync(join(root, 'ui', 'TsundereRoute.UI', 'Assets', 'TitleBarLogo.png'), png['titlebar']);
mkdirSync(logo('previews'), { recursive: true });
for (const s of [16, 20, 24, 32]) writeFileSync(logo('previews', `logo-${s}.png`), png[`ico-${s}`]);
console.log('logo assets regenerated');
