"""Exercise the native session header bridge over loopback with synthetic values."""
import os
import queue
import socket
import subprocess
import sys
import threading
import time
from pathlib import Path

engine, media = map(lambda p: Path(p).resolve(), sys.argv[1:3])
port = None
for base in range(28000, 28100, 3):
    sockets = []
    try:
        for n in range(3):
            s = socket.socket(); sockets.append(s); s.bind(('0.0.0.0', base + n))
        port = base; break
    except OSError: pass
    finally:
        for s in sockets: s.close()
if port is None: raise RuntimeError('No available test ports')
env = os.environ.copy()
env.update(PATH=str(media / 'bin') + os.pathsep + env['PATH'],
           GST_PLUGIN_SYSTEM_PATH_1_0=str(media / 'lib/gstreamer-1.0'), GST_PLUGIN_PATH_1_0='',
           GST_PLUGIN_SCANNER_1_0=str(media / 'bin/gst-plugin-scanner.exe'), POPCORNAIRPLAY_LYRICS_EVENTS='1',
           POPCORNAIRPLAY_DIAGNOSTICS='1')
process = subprocess.Popen([str(engine), '-n', 'PopCornAirplayDiagnostic', '-nh', '-p', 'tcp', str(port)],
                           cwd=media, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                           stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW)
lines = queue.Queue()
def read_output():
    for line in process.stdout: lines.put(line.decode('utf-8', 'replace').strip())
threading.Thread(target=read_output, daemon=True).start()
try:
    deadline = time.monotonic() + 15
    while True:
        try:
            # UxPlay assigns the second TCP port to the RTSP/HTTP listener.
            client = socket.create_connection(('127.0.0.1', port + 1), timeout=1); break
        except OSError:
            if process.poll() is not None or time.monotonic() > deadline: raise RuntimeError('Receiver did not start')
            time.sleep(.2)
    with client:
        client.sendall(b'OPTIONS * RTSP/1.0\r\nCSeq: 1\r\nDACP-ID: ABCD1234\r\nActive-Remote: 12345\r\n\r\n')
        response = client.recv(4096)
        observed = []
        deadline = time.monotonic() + 5
        required = {'POPCORNAIRPLAY_DACP 127.0.0.1 ABCD1234 12345', 'POPCORNAIRPLAY_STAGE OPTIONS session 200'}
        while time.monotonic() < deadline and required:
            try: line = lines.get(timeout=.2)
            except queue.Empty: continue
            observed.append(line)
            required.discard(line)
        if required: raise RuntimeError(f'Native events missing: {required}; response={response[:100]!r}')
        print('PASS Native DACP session bridge and safe negotiation diagnostics')
finally:
    process.terminate()
    try: process.wait(timeout=5)
    except subprocess.TimeoutExpired: process.kill(); process.wait()
