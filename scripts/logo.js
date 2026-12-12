#!/usr/bin/env node
// Writes the logo of MatGit in its levels of detail (docs/logo and src/MatGit/wwwroot/img/logo, the favicon of wwwroot):
//   mark      the full mark (64 x 64): a commit graph on the bronze tile: the main line with two commits (white) and a branch (light bronze) that leaves it
//             with its own commit and merges back into it
//   favicon   the small mark (32 x 32): the same graph with thicker lines and bigger commits, so it still reads at 16 px
//   maskable  the mark without corners, the graph inside the safe zone (Android adaptive icons)
//   mono      one colour (currentColor) for places that tint it; the branch is a little lighter
//   logo      the mark with the word mark (light surfaces), logo-dark (dark surfaces)
// The glyph of the menu (24 x 24, a line icon like the toolkit's) is the symbol mat-i-matgit of wwwroot/img/app-icons.svg.
// The PNG icons are made from these files with scripts/icons.ps1 (Playwright's headless shell).
//   node scripts/logo.js
const fs = require('fs');
const path = require('path');

const accent = '#7C5A00';
const tint = '#EAD8B7';
const light = '#D5A646';
const root = path.join(__dirname, '..');

// the graph of the 64 x 64 mark (without its background): the main line, its two commits, the branch with its commit and the curve back into the line
function graph(main, branch) {
  return `<path d="M42 29.5C42 37.5 35 40.5 23 40.5" fill="none" stroke="${branch}" stroke-width="5" stroke-linecap="round"/>` +
    `<circle cx="42" cy="23.5" r="6" fill="${branch}"/>` +
    `<path d="M23 16v32" stroke="${main}" stroke-width="5" stroke-linecap="round"/>` +
    `<circle cx="23" cy="16" r="6" fill="${main}"/><circle cx="23" cy="48" r="6" fill="${main}"/>`;
}

const markShapes = graph('#fff', tint);

const files = {
  'matgit-mark.svg':
    `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" role="img" aria-label="MatGit">\n` +
    `  <rect width="64" height="64" rx="14" fill="${accent}"/>\n  ${markShapes}\n</svg>\n`,
  'matgit-favicon.svg':
    `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32" role="img" aria-label="MatGit">\n` +
    `  <rect width="32" height="32" rx="7" fill="${accent}"/>\n` +
    `  <path d="M21.5 15.5C21.5 19.5 18 21 11 21" fill="none" stroke="${tint}" stroke-width="3.5" stroke-linecap="round"/>\n` +
    `  <path d="M11 8v16" stroke="#fff" stroke-width="3.5" stroke-linecap="round"/>\n` +
    `  <circle cx="11" cy="8" r="4" fill="#fff"/><circle cx="11" cy="24.5" r="4" fill="#fff"/><circle cx="21.5" cy="11.5" r="4" fill="${tint}"/>\n</svg>\n`,
  'matgit-maskable.svg':
    `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" role="img" aria-label="MatGit">\n` +
    `  <rect width="64" height="64" fill="${accent}"/>\n  <g transform="translate(9.6 9.6) scale(0.7)">${markShapes}</g>\n</svg>\n`,
  'matgit-mono.svg':
    `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" role="img" aria-label="MatGit">\n` +
    `  <g opacity=".6"><path d="M42 29.5C42 37.5 35 40.5 23 40.5" fill="none" stroke="currentColor" stroke-width="5" stroke-linecap="round"/>` +
    `<circle cx="42" cy="23.5" r="6" fill="currentColor"/></g>\n` +
    `  <path d="M23 16v32" stroke="currentColor" stroke-width="5" stroke-linecap="round"/><circle cx="23" cy="16" r="6" fill="currentColor"/><circle cx="23" cy="48" r="6" fill="currentColor"/>\n</svg>\n`,
  'matgit-logo.svg': wordmark('#1F1E1B', accent),
  'matgit-logo-dark.svg': wordmark('#F4F2EF', light),
};

function wordmark(text, second) {
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 150 40" width="150" height="40" role="img" aria-label="MatGit">\n` +
    `  <rect x="2" y="2" width="36" height="36" rx="8" fill="${accent}"/><g transform="translate(2 2) scale(0.5625)">${markShapes}</g>\n` +
    `  <text x="48" y="28.5" font-family="'Segoe UI','Helvetica Neue',Arial,sans-serif" font-size="22" font-weight="700" letter-spacing="-0.4" fill="${text}">Mat<tspan fill="${second}">Git</tspan></text>\n</svg>\n`;
}

for (const dir of [path.join(root, 'docs', 'logo'), path.join(root, 'src', 'MatGit', 'wwwroot', 'img', 'logo')]) {
  fs.mkdirSync(dir, { recursive: true });
  for (const [name, svg] of Object.entries(files)) {
    fs.writeFileSync(path.join(dir, name), svg);
  }
}

fs.writeFileSync(path.join(root, 'src', 'MatGit', 'wwwroot', 'favicon.svg'), files['matgit-favicon.svg']);
console.log(`wrote ${Object.keys(files).length} files into docs/logo and wwwroot/img/logo, and wwwroot/favicon.svg`);
