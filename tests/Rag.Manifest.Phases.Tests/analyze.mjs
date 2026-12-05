// Local JSON only. No network, process inspection, GC or packages.
import fs from 'node:fs';
import path from 'node:path';

const root = process.argv[2];
if (!root) throw new Error('usage: node analyze.mjs RUN_DIRECTORY');
const streamFile = path.join(root, 'samples.jsonl');
const samples = fs.existsSync(streamFile) ? fs.readFileSync(streamFile, 'utf8').trim().split('\n').filter(Boolean).map(line => JSON.parse(line))
  : JSON.parse(fs.readFileSync(path.join(root, 'samples.json'), 'utf8'));
const result = JSON.parse(fs.readFileSync(path.join(root, 'result.json'), 'utf8'));
if (result.outcome !== 'Passed') throw new Error('A complete passing run is required');
const rows = [];
const starts = new Map();
for (const sample of samples) {
  const suffix = sample.phase.endsWith('.begin') ? 'begin' : sample.phase.endsWith('.end') ? 'end' : null;
  if (!suffix) continue;
  const phase = sample.phase.slice(0, -suffix.length - 1);
  if (phase === 'window') continue; // Cross-thread operation boundaries are paired separately below.
  const key = JSON.stringify([sample.window, sample.store, sample.lane, sample.operation, sample.thread, phase]);
  if (suffix === 'begin') { starts.set(key, sample); continue; }
  const start = starts.get(key);
  if (!start) continue;
  starts.delete(key);
  const interval = samples.filter(x => x.elapsedMs >= start.elapsedMs && x.elapsedMs <= sample.elapsedMs);
  rows.push({window: sample.window, store: sample.store ?? 'core', lane: sample.lane ?? 'unspecified', operation: sample.operation, thread: sample.thread, phase,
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
const groups = new Map();
for (const row of rows) {
  const key = JSON.stringify([row.window, row.store, row.lane, row.phase]);
  const group = groups.get(key) ?? {window: row.window, store: row.store, lane: row.lane, phase: row.phase,
    count: 0, durationMs: 0, allocatedThreadBytes: 0, sampledPrivatePeakBytes: 0};
  group.count++; group.durationMs += row.durationMs; group.allocatedThreadBytes += row.allocatedThreadBytes;
  group.sampledPrivatePeakBytes = Math.max(group.sampledPrivatePeakBytes, row.sampledPrivatePeakBytes); groups.set(key, group);
}
const windowStarts = new Map(), windows = [];
for (const sample of samples) {
  if (sample.phase === 'window.begin') windowStarts.set(sample.window, sample);
  if (sample.phase !== 'window.end' || !windowStarts.has(sample.window)) continue;
  const start = windowStarts.get(sample.window); windowStarts.delete(sample.window);
  const interval = samples.filter(x => x.window === sample.window && x.elapsedMs >= start.elapsedMs && x.elapsedMs <= sample.elapsedMs);
  windows.push({window: sample.window, durationMs: sample.elapsedMs - start.elapsedMs, eventCount: interval.length,
    allocatedProcessBytes: sample.totalAllocatedBytes - start.totalAllocatedBytes,
    observerAllocatedBytes: sample.observerAllocatedBefore - start.observerAllocatedBefore,
    sampledPrivatePeakBytes: Math.max(...interval.map(x => x.privateBytes)),
    sampledWorkingSetPeakBytes: Math.max(...interval.map(x => x.workingSetBytes)),
    observedHeapEstimatePeakBytes: Math.max(...interval.map(x => x.heapEstimateBytes)),
    observedLastGcCommittedPeakBytes: Math.max(...interval.map(x => x.lastGcCommittedBytes)),
    observedMinimumFreeMiB: Math.min(...interval.map(x => x.freeMiB))});
}
const report = {synthetic: true, forcedGC: false, noCapacityClaim: true,
  eventCount: samples.length, streamedObserver: fs.existsSync(streamFile), fullWindow: result.fullWindow ?? false,
  measurementsIncludeObserver: true, intervalsOverlapDoNotSum: true,
  sampledProcessPrivatePeakBytes: Math.max(...samples.map(x => x.privateBytes)),
  sampledProcessWorkingSetPeakBytes: Math.max(...samples.map(x => x.workingSetBytes)),
  observedLastGcCommittedPeakBytes: Math.max(...samples.map(x => x.lastGcCommittedBytes)),
  observedHeapEstimatePeakBytes: Math.max(...samples.map(x => x.heapEstimateBytes)),
  observedMinimumFreeMiB: Math.min(...samples.map(x => x.freeMiB)), windows, groups: [...groups.values()], rows};
fs.writeFileSync(path.join(root, 'phases.json'), JSON.stringify(report, null, 2) + '\n');
const comparisons = new Set(rows.filter(x => x.phase === 'library.compare-current').map(x => `${x.window}:${x.operation}`));
console.log(JSON.stringify({...report, rows: rows.filter(x => comparisons.has(`${x.window}:${x.operation}`))}, null, 2));
