// Local JSON only. No network, process inspection, GC or packages.
import fs from 'node:fs';
import path from 'node:path';

const root = process.argv[2];
if (!root) throw new Error('usage: node analyze.mjs RUN_DIRECTORY');
const samples = JSON.parse(fs.readFileSync(path.join(root, 'samples.json'), 'utf8'));
const result = JSON.parse(fs.readFileSync(path.join(root, 'result.json'), 'utf8'));
if (result.outcome !== 'Passed') throw new Error('A complete passing run is required');
const rows = [];
const starts = new Map();
for (const sample of samples) {
  const suffix = sample.phase.endsWith('.begin') ? 'begin' : sample.phase.endsWith('.end') ? 'end' : null;
  if (!suffix) continue;
  const phase = sample.phase.slice(0, -suffix.length - 1);
  const key = JSON.stringify([sample.window, sample.operation, sample.thread, phase]);
  if (suffix === 'begin') { starts.set(key, sample); continue; }
  const start = starts.get(key);
  if (!start) continue;
  starts.delete(key);
  const interval = samples.filter(x => x.elapsedMs >= start.elapsedMs && x.elapsedMs <= sample.elapsedMs);
  rows.push({window: sample.window, operation: sample.operation, thread: sample.thread, phase,
    durationMs: sample.elapsedMs - start.elapsedMs,
    allocatedProcessBytes: sample.totalAllocatedBytes - start.totalAllocatedBytes,
    allocatedThreadBytes: sample.threadAllocatedBytes - start.threadAllocatedBytes,
    observerAllocatedBytes: sample.observerAllocatedBefore - start.observerAllocatedBefore,
    privateStartBytes: start.privateBytes, privateEndBytes: sample.privateBytes,
    sampledPrivatePeakBytes: Math.max(...interval.map(x => x.privateBytes)),
    sampledWorkingSetPeakBytes: Math.max(...interval.map(x => x.workingSetBytes)),
    heapEstimateStartBytes: start.heapEstimateBytes, heapEstimateEndBytes: sample.heapEstimateBytes,
    lastGcCommittedStartBytes: start.lastGcCommittedBytes, lastGcCommittedEndBytes: sample.lastGcCommittedBytes,
    gen0: sample.gen0 - start.gen0, gen1: sample.gen1 - start.gen1, gen2: sample.gen2 - start.gen2});
}
const report = {synthetic: true, forcedGC: false, noCapacityClaim: true,
  measurementsIncludeObserver: true, intervalsOverlapDoNotSum: true,
  sampledProcessPrivatePeakBytes: Math.max(...samples.map(x => x.privateBytes)),
  sampledProcessWorkingSetPeakBytes: Math.max(...samples.map(x => x.workingSetBytes)),
  observedLastGcCommittedPeakBytes: Math.max(...samples.map(x => x.lastGcCommittedBytes)),
  observedHeapEstimatePeakBytes: Math.max(...samples.map(x => x.heapEstimateBytes)),
  observedMinimumFreeMiB: Math.min(...samples.map(x => x.freeMiB)), rows};
fs.writeFileSync(path.join(root, 'phases.json'), JSON.stringify(report, null, 2) + '\n');
const comparisons = new Set(rows.filter(x => x.phase === 'library.compare-current').map(x => `${x.window}:${x.operation}`));
console.log(JSON.stringify({...report, rows: rows.filter(x => comparisons.has(`${x.window}:${x.operation}`))}, null, 2));
