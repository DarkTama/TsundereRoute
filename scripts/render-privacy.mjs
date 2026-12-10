// Writes the plain-text privacy pages shown by the installer (InfoBeforeFile) from
// PRIVACY.md and PRIVACY.id.md. Run after editing either policy: node scripts/render-privacy.mjs
import { readFileSync, writeFileSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');

// Markdown to plain text for Inno Setup's information page: links become "text (url)",
// emphasis and code marks are dropped, headings get a blank line before them, and the
// cross-language link line at the top is removed.
function toPlainText(markdown) {
  const out = [];
  for (const raw of markdown.split(/\r?\n/)) {
    if (/^(Bahasa Indonesia|English):\s/.test(raw)) continue;
    let line = raw
      .replace(/\[([^\]]+)\]\(([^)]+)\)/g, '$1 ($2)')
      .replace(/\*\*([^*]+)\*\*/g, '$1')
      .replace(/`([^`]+)`/g, '$1');
    const heading = line.match(/^#{1,6}\s+(.*)$/);
    if (heading) {
      if (out.length > 0 && out[out.length - 1] !== '') out.push('');
      line = heading[1];
    }
    // Collapse the blank lines left behind by removed or heading lines.
    if (line === "" && (out.length === 0 || out[out.length - 1] === "")) continue;
    out.push(line);
  }
  return out.join('\r\n').replace(/\s+$/, '') + '\r\n';
}

const pages = { 'PRIVACY.md': 'privacy-en.txt', 'PRIVACY.id.md': 'privacy-id.txt' };
for (const [source, target] of Object.entries(pages)) {
  const text = toPlainText(readFileSync(join(root, source), 'utf8'));
  writeFileSync(join(root, 'installer', target), text, 'utf8');
}
console.log('privacy text regenerated');
