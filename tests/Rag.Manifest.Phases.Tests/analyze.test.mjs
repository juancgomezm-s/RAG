// Own measurement-contract fixtures only. Not performance or application evidence.
import fs from 'node:fs';
import path from 'node:path';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';

const root = path.resolve(process.argv[2] ?? '');
const allowed = path.resolve('artifacts') + path.sep;
assert(process.argv[2] && root.startsWith(allowed) && !fs.existsSync(root), 'fresh own artifacts required');
fs.mkdirSync(root, {recursive: true});
const samples = [];
function event(phase, time, store, lane, allocated, memory = 10) {
  samples.push({window: 'own', phase, elapsedMs: time, operation: 1, thread: 1, store, lane,
    totalAllocatedBytes: allocated, threadAllocatedBytes: allocated, observerAllocatedBefore: 0,
    privateBytes: memory, workingSetBytes: memory * 2, heapEstimateBytes: 1,
    lastGcCommittedBytes: 2, gen0: 0, gen1: 0, gen2: 0, freeMiB: 4000});
}
event('window.begin', -1, 'probe', 'publish.request', 0);
event('load.validation.begin', 0, 'core', 'publish.worker', 0);
event('load.validation.begin', 1, 'workbench', 'harness.poll', 10);
event('sample', 2, 'sampler', 'probe', 15, 99);
event('load.validation.end', 3, 'workbench', 'harness.poll', 20);
event('load.validation.end', 4, 'core', 'publish.worker', 40);
event('window.end', 5, 'probe', 'publish.worker', 50);
fs.writeFileSync(path.join(root, 'samples.jsonl'), samples.map(x => JSON.stringify(x)).join('\n') + '\n');
fs.writeFileSync(path.join(root, 'result.json'), JSON.stringify({outcome: 'Passed', fullWindow: true}));
const analyze = () => spawnSync(process.execPath, [path.join(import.meta.dirname, 'analyze.mjs'), root], {encoding: 'utf8', timeout: 10000});
assert.equal(analyze().status, 0);
let report = JSON.parse(fs.readFileSync(path.join(root, 'phases.json')));
assert.equal(report.rows.length, 2, 'overlapping stores must not close each other');
assert.equal(report.rows.find(x => x.store === 'core').allocatedThreadBytes, 40);
assert.equal(report.rows.find(x => x.store === 'workbench').allocatedThreadBytes, 10);
assert(report.rows.every(x => x.sampledPrivatePeakBytes === 99), 'include intermediate peak');
assert.equal(report.groups.length, 2, 'polling stays a separate group');
assert.equal(report.windows.length, 1);
assert.equal(report.windows[0].allocatedProcessBytes, 50, 'window may end on another lane');
assert(report.noCapacityClaim && report.intervalsOverlapDoNotSum && report.streamedObserver && !report.forcedGC);
// Historical array samples with no new labels remain readable.
fs.unlinkSync(path.join(root, 'samples.jsonl'));
fs.writeFileSync(path.join(root, 'samples.json'), JSON.stringify(samples.map(({store, lane, ...old}) => old)));
assert.equal(analyze().status, 0);
report = JSON.parse(fs.readFileSync(path.join(root, 'phases.json')));
assert.equal(report.streamedObserver, false);
fs.writeFileSync(path.join(root, 'result.json'), JSON.stringify({outcome: 'StoppedSafetyBudget'}));
assert.notEqual(analyze().status, 0, 'incomplete run must not yield passing measurements');
console.log('PASS: measurement-contract controls; no performance claim.');
