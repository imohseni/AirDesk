const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const os = require('node:os');
const path = require('node:path');
const { spawn } = require('node:child_process');

test('resumes a partial file after a truncated HTTP response', async () => {
  const data = Buffer.from('PopCornAirplay download recovery test payload');
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'popcornairplay-test-'));
  const dest = path.join(dir, 'payload');
  fs.writeFileSync(dest, data.subarray(0, 5));
  const ranges = [];
  const server = http.createServer((req, res) => {
    const start = Number((req.headers.range || 'bytes=0-').match(/bytes=(\d+)-/)[1]);
    ranges.push(start);
    res.writeHead(206, {
      'Content-Length': data.length - start,
      'Content-Range': `bytes ${start}-${data.length - 1}/${data.length}`
    });
    if (ranges.length === 1) {
      res.write(data.subarray(start, start + 7));
      setTimeout(() => res.destroy(), 150);
    } else res.end(data.subarray(start));
  });
  try {
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    const url = `http://127.0.0.1:${server.address().port}/payload`;
    const command = `$ErrorActionPreference='Stop'; . $env:TEST_HELPER; Get-ResumableFile -Uri $env:TEST_URL -Destination $env:TEST_DEST -ExpectedBytes ${data.length}`;
    const encoded = Buffer.from(command, 'utf16le').toString('base64');
    const result = await new Promise((resolve, reject) => {
      const child = spawn('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', encoded], {
        env: { ...process.env, TEST_HELPER: path.resolve(__dirname, '../download-resumable.ps1'), TEST_URL: url, TEST_DEST: dest }
      });
      let output = '';
      child.stdout.on('data', chunk => output += chunk);
      child.stderr.on('data', chunk => output += chunk);
      child.on('error', reject);
      child.on('close', code => resolve({ code, output }));
    });
    assert.equal(result.code, 0, result.output);
    assert.deepEqual(fs.readFileSync(dest), data);
    assert.equal(ranges[0], 5);
    assert.ok(ranges.length >= 2 && ranges[1] > 5, JSON.stringify(ranges));
  } finally {
    await new Promise(resolve => server.close(resolve));
    fs.rmSync(dir, { recursive: true, force: true });
  }
});
