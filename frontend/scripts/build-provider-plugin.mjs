import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { build } from 'vite';

const frontendRoot = fileURLToPath(new URL('..', import.meta.url));
const [entry, outputDirectory, entryFile, globalName] = process.argv.slice(2);
if (!entry || !outputDirectory || !/^[a-z0-9][a-z0-9.-]*\.kind\.js$/.test(entryFile ?? '') ||
    !/^PipelineBuilderPlugin_[A-Za-z0-9_]+$/.test(globalName ?? '')) {
  throw new Error('Usage: node build-provider-plugin.mjs <entry.ts> <output-directory> <kind-id>.kind.js <global-name>');
}

await build({
  configFile: false,
  root: frontendRoot,
  base: './',
  publicDir: false,
  define: { 'process.env.NODE_ENV': JSON.stringify('production') },
  logLevel: 'warn',
  build: {
    lib: { entry: path.resolve(entry), name: globalName, formats: ['iife'], fileName: () => entryFile },
    outDir: path.resolve(outputDirectory),
    emptyOutDir: true,
    assetsInlineLimit: 1024 * 1024,
    rollupOptions: {
      external: ['react'],
      output: { globals: { react: 'React' }, assetFileNames: 'assets/[name]-[hash][extname]' },
    },
  },
});
