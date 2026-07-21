'use strict';

const fs = require('fs');
const net = require('net');
const tls = require('tls');
const path = require('path');

function readInput() {
  return new Promise((resolve, reject) => {
    let text = '';
    process.stdin.setEncoding('utf8');
    process.stdin.on('data', (chunk) => { text += chunk; });
    process.stdin.on('end', () => { try { resolve(JSON.parse(text)); } catch (error) { reject(error); } });
    process.stdin.on('error', reject);
  });
}

function smtpSession(socket) {
  let pending = [];
  let buffer = '';
  socket.setEncoding('utf8');
  socket.on('data', (chunk) => {
    buffer += chunk;
    while (true) {
      const lines = buffer.split(/\r?\n/);
      if (lines.length < 2) break;
      let end = -1;
      for (let i = 0; i < lines.length - 1; i += 1) {
        if (/^\d{3} /.test(lines[i])) { end = i; break; }
      }
      if (end < 0) break;
      const response = lines.slice(0, end + 1).join('\n');
      buffer = lines.slice(end + 1).join('\r\n');
      const waiter = pending.shift();
      if (waiter) waiter.resolve(response);
    }
  });
  socket.on('error', (error) => { const waiter = pending.shift(); if (waiter) waiter.reject(error); });
  return {
    response() { return new Promise((resolve, reject) => pending.push({ resolve, reject })); },
    async command(command, expected) {
      socket.write(command + '\r\n');
      const reply = await this.response();
      const code = Number(reply.slice(0, 3));
      if (!expected.includes(code)) throw new Error(`SMTP command was rejected (${code}).`);
      return reply;
    }
  };
}

function header(value) { return String(value || '').replace(/[\r\n]+/g, ' '); }
function wrapBase64(value) { return value.match(/.{1,76}/g)?.join('\r\n') || ''; }
function dotStuff(value) { return value.replace(/(^|\r\n)\./g, '$1..'); }

function message(input) {
  const boundary = `OfficePilot-${Date.now().toString(16)}`;
  const lines = [
    `From: ${header(input.from)}`, `To: ${header(input.to)}`, `Subject: ${header(input.subject)}`,
    'MIME-Version: 1.0', `Content-Type: multipart/mixed; boundary="${boundary}"`, '',
    `--${boundary}`, 'Content-Type: text/plain; charset=utf-8', 'Content-Transfer-Encoding: base64', '',
    wrapBase64(Buffer.from(String(input.body || ''), 'utf8').toString('base64'))
  ];
  if (input.attachmentPath) {
    const bytes = fs.readFileSync(input.attachmentPath);
    const name = header(path.basename(input.attachmentPath)).replace(/"/g, '');
    lines.push('', `--${boundary}`, `Content-Type: application/octet-stream; name="${name}"`,
      'Content-Transfer-Encoding: base64', `Content-Disposition: attachment; filename="${name}"`, '',
      wrapBase64(bytes.toString('base64')));
  }
  lines.push('', `--${boundary}--`, '');
  return dotStuff(lines.join('\r\n'));
}

async function main() {
  const input = await readInput();
  for (const field of ['host', 'username', 'password', 'from', 'to', 'subject']) {
    if (!input[field]) throw new Error(`Missing required SMTP field: ${field}`);
  }
  const raw = net.connect({ host: input.host, port: Number(input.port || 587), timeout: 30000 });
  const rawSession = smtpSession(raw);
  const greeting = await rawSession.response();
  if (!greeting.startsWith('220')) throw new Error('SMTP server did not provide a greeting.');
  await rawSession.command('EHLO officepilot.local', [250]);
  raw.write('STARTTLS\r\n');
  const startTlsReply = await rawSession.response();
  if (!startTlsReply.startsWith('220')) throw new Error('SMTP server rejected STARTTLS.');
  raw.removeAllListeners('data');
  const secure = tls.connect({ socket: raw, servername: input.host, minVersion: 'TLSv1.2', rejectUnauthorized: true });
  await new Promise((resolve, reject) => { secure.once('secureConnect', resolve); secure.once('error', reject); });
  const session = smtpSession(secure);
  await session.command('EHLO officepilot.local', [250]);
  await session.command('AUTH LOGIN', [334]);
  await session.command(Buffer.from(input.username, 'utf8').toString('base64'), [334]);
  await session.command(Buffer.from(input.password, 'utf8').toString('base64'), [235]);
  await session.command(`MAIL FROM:<${header(input.from)}>`, [250]);
  await session.command(`RCPT TO:<${header(input.to)}>`, [250, 251]);
  await session.command('DATA', [354]);
  secure.write(message(input) + '\r\n.\r\n');
  const accepted = await session.response();
  if (!accepted.startsWith('250')) throw new Error('SMTP server rejected the message body.');
  await session.command('QUIT', [221]);
  secure.end();
  process.stdout.write(JSON.stringify({ accepted: true }));
}

main().catch((error) => {
  process.stderr.write(String(error && error.message ? error.message : error));
  process.exitCode = 1;
});
