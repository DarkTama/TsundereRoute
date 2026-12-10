// Regenerates the installer's large wizard side images (Welcome and Finish pages)
// from assets/logo/logo.svg: the logo centred on white, one 24-bit BMP per DPI scale.
// Needs Node and Microsoft Edge: node scripts/render-wizard.mjs
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const edge = process.env.EDGE ?? 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe';

// Inno Setup 6 modern style: 164x314 at 100 %, scaled with the Windows display scale steps.
const BASE_W = 164;
const BASE_H = 314;
const SCALES = [1, 1.25, 1.5, 1.75, 2, 2.25, 2.5, 3];
// The logo's side as a share of the image width, centred on both axes.
const LOGO_SHARE = 0.72;
const BACKGROUND = '#FFFFFF';

const sizes = SCALES.map((f) => ({ w: Math.round(BASE_W * f), h: Math.round(BASE_H * f) }));
const svg = readFileSync(join(root, 'assets', 'logo', 'logo.svg'), 'utf8');

const jobs = sizes.map(({ w, h }) => ({ w, h, side: Math.round(w * LOGO_SHARE) }));
const html = `<!doctype html><meta charset="utf-8"><pre id="out"></pre><script>
const svg = ${JSON.stringify(svg).replace(/</g, '\\u003c')};
const jobs = ${JSON.stringify(jobs)};
(async () => {
  const out = [];
  for (const job of jobs) {
    const sized = svg.replace(/width="\\d+" height="\\d+"/, 'width="' + job.side + '" height="' + job.side + '"');
    const img = new Image();
    img.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(sized);
    await img.decode();
    const canvas = document.createElement('canvas');
    canvas.width = job.w;
    canvas.height = job.h;
    const ctx = canvas.getContext('2d');
    ctx.fillStyle = '${BACKGROUND}';
    ctx.fillRect(0, 0, job.w, job.h);
    const x = Math.round((job.w - job.side) / 2);
    const y = Math.round((job.h - job.side) / 2);
    ctx.drawImage(img, x, y, job.side, job.side);
    const data = ctx.getImageData(0, 0, job.w, job.h).data;
    out.push(btoa(Array.from(data, (b) => String.fromCharCode(b)).join('')));
  }
  document.getElementById('out').textContent = 'BEGIN' + JSON.stringify(out) + 'END';
})();
</script>`;

const work = mkdtempSync(join(tmpdir(), 'tr-wizard-'));
const page = join(work, 'render.html');
writeFileSync(page, html);
const dom = execFileSync(edge, ['--headless', '--disable-gpu', `--user-data-dir=${join(work, 'profile')}`,
  '--virtual-time-budget=5000', '--dump-dom', pathToFileURL(page).href], { maxBuffer: 256 << 20 }).toString();
const match = dom.match(/BEGIN(\[.*\])END/s);
if (!match) throw new Error('Edge did not return rendered images');
const pixels = JSON.parse(match[1]);

// 24-bit bottom-up BMP from RGBA pixels.
function bmp(rgba, w, h) {
  const stride = (w * 3 + 3) & ~3;
  const out = Buffer.alloc(54 + stride * h);
  out.write('BM');
  out.writeUInt32LE(out.length, 2);
  out.writeUInt32LE(54, 10);
  out.writeUInt32LE(40, 14);
  out.writeInt32LE(w, 18);
  out.writeInt32LE(h, 22);
  out.writeUInt16LE(1, 26);
  out.writeUInt16LE(24, 28);
  out.writeUInt32LE(stride * h, 34);
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const from = (y * w + x) * 4;
      const to = 54 + (h - 1 - y) * stride + x * 3;
      out[to] = rgba[from + 2];
      out[to + 1] = rgba[from + 1];
      out[to + 2] = rgba[from];
    }
  }
  return out;
}

sizes.forEach(({ w, h }, i) => {
  const rgba = Buffer.from(pixels[i], 'base64');
  writeFileSync(join(root, 'installer', `wizard-large-${w}.bmp`), bmp(rgba, w, h));
});
console.log(`wizard images regenerated: ${sizes.map((s) => `${s.w}x${s.h}`).join(', ')}`);
