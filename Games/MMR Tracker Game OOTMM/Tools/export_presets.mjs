import { build } from 'esbuild';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { execFileSync } from 'node:child_process';

// Run OoTMM's own settings and item-pool transforms; no ROM or seed placement is generated.
const source = path.resolve(process.argv[2]);
const pack = path.resolve(process.argv[3] ?? path.join(import.meta.dirname, '../Logic Packs/OOTMM.logicpack.json'));
const output = path.resolve(process.argv[4] ?? path.join(import.meta.dirname, '../Data/Presets.json'));
const work = await mkdtemp(path.join(tmpdir(), 'ootmm-presets-'));
const common = { bundle: true, platform: 'node', format: 'esm', nodePaths: [path.join(import.meta.dirname, 'node_modules')],
  banner: { js: "import { createRequire } from 'node:module'; const require = createRequire(import.meta.url);" } };
try {
  const dataBuild = path.join(source, 'packages/data/build');
  const dataScript = path.join(work, 'data.mjs');
  await build({ ...common, entryPoints: [path.join(dataBuild, 'run.ts')], outfile: dataScript,
    define: { 'import.meta.dirname': JSON.stringify(dataBuild) } });
  execFileSync(process.execPath, [dataScript], { stdio: ['ignore', 'ignore', 'inherit'] });
  const presetsScript = path.join(work, 'presets.mjs');
  await build({ ...common, entryPoints: [path.join(import.meta.dirname, 'read_presets.ts')], outfile: presetsScript,
    alias: {
      '@ootmm/core': path.join(source, 'packages/core/src/index.ts'),
      '@ootmm/data': path.join(source, 'packages/data/lib/index.ts'),
      '@ootmm/logic': path.join(source, 'packages/logic/src/index.ts'),
      'ootmm-presets': path.join(source, 'packages/generator/lib/combo/presets.ts'),
    } });
  execFileSync(process.execPath, [presetsScript, pack, output], { stdio: ['ignore', 'inherit', 'inherit'] });
} finally {
  await rm(work, { recursive: true, force: true });
}
