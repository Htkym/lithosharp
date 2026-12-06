import { renameSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const hold = process.argv[2] === 'hold';
if (hold) {
  writeFileSync(process.stdout.fd, 'fixture stdout\n');
  writeFileSync(process.stderr.fd, 'fixture stderr\n');
}
const marker = join(process.env.LITHOSHARP_PROCESS_FIXTURE, hold ? 'holder.pid' : 'worker.pid');
writeFileSync(marker + '.tmp', String(process.pid));
renameSync(marker + '.tmp', marker);
setTimeout(() => {}, 120_000);
