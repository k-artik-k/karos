import esbuild from 'esbuild';
import fs from 'node:fs';
import path from 'node:path';

const distDir = path.resolve('dist');
fs.mkdirSync(distDir, { recursive: true });

await esbuild.build({
  entryPoints: ['src/main.ts'],
  bundle: true,
  format: 'iife',
  target: ['chrome120'],
  outfile: path.join(distDir, 'app.js'),
  minify: false,
  sourcemap: false,
});

fs.copyFileSync('index.html', path.join(distDir, 'index.html'));
fs.copyFileSync('src/styles/karos.css', path.join(distDir, 'karos.css'));
console.log('KAROS.Renderer built to dist/');
