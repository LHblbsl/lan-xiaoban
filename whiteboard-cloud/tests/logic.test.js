'use strict';
const assert = require('assert');
process.env.ENV_ID = 'unit-test-env';
process.env.WB_API_KEY = 'unit-test-key';
process.env.WB_CLIENT_TOKEN = 'unit-client-token';
process.env.WB_ADMIN_TOKEN = 'unit-admin-token-long-enough';
const api = require('../index.js');
const t = api._test;

(async () => {
  assert.strictEqual(t.safeFp('WB-' + 'a'.repeat(24)), 'WB-' + 'a'.repeat(24));
  assert.strictEqual(t.safeFp('SD-1234'), '');
  assert.strictEqual(t.safeHardware('HW-' + 'b'.repeat(24)), 'HW-' + 'b'.repeat(24));
  assert.strictEqual(t.compareVersion('1.0.10', '1.0.2'), 1);
  assert.strictEqual(t.compareVersion('1.0.0', '1.0.0'), 0);
  assert.strictEqual(t.compareVersion('0.9', '1.0'), -1);

  const info = t.sanitizeInfo({ cpu: 'x'.repeat(400), ramMb: 999999999, secret: 'do not store', config: { startWithWindows: true, toolbarScale: 1.2, evil: 1 } });
  assert.strictEqual(info.cpu.length, 180);
  assert.strictEqual(info.secret, undefined);
  assert.strictEqual(info.config.evil, undefined);
  assert.strictEqual(info.config.startWithWindows, true);

  const jpeg = Buffer.alloc(200, 0); jpeg[0] = 0xff; jpeg[1] = 0xd8; jpeg[2] = 0xff;
  const img = { name: 'a.jpg', data: jpeg.toString('base64') };
  const picked = t.pickImages([img, img, img]);
  assert.strictEqual(picked.list.length, 3);
  assert.strictEqual(picked.list[0].mime, 'image/jpeg');
  assert.deepStrictEqual(t.pickImages([img, img, img, img]).list, []);
  assert.deepStrictEqual(t.pickImages([{ name: 'x', data: Buffer.from('not image').toString('base64') }]).list, []);
  assert.deepStrictEqual(t.pickImages('not-an-array').list, []);

  function wav(seconds) {
    const data = Buffer.alloc(Math.round(16000 * 2 * seconds));
    const b = Buffer.alloc(44 + data.length);
    b.write('RIFF', 0); b.writeUInt32LE(36 + data.length, 4); b.write('WAVE', 8);
    b.write('fmt ', 12); b.writeUInt32LE(16, 16); b.writeUInt16LE(1, 20); b.writeUInt16LE(1, 22);
    b.writeUInt32LE(16000, 24); b.writeUInt32LE(32000, 28); b.writeUInt16LE(2, 32); b.writeUInt16LE(16, 34);
    b.write('data', 36); b.writeUInt32LE(data.length, 40); return b;
  }
  const good = t.pickAudio({ data: wav(1).toString('base64') });
  assert.strictEqual(good.bad, false); assert.strictEqual(good.item.seconds, 1); assert.strictEqual(good.item.mime, 'audio/wav');
  const tooLong = t.pickAudio({ data: wav(41).toString('base64') });
  assert.strictEqual(tooLong.item, null); assert.strictEqual(tooLong.bad, true);
  assert.strictEqual(t.pickAudio({ data: 'AAAA' }).bad, true);
  const fake = Buffer.from('RIFFxxxxWAVEfmt notpcm'); assert.strictEqual(t.pickAudio({ data: fake.toString('base64') }).bad, true);

  const adminWithClient = await t.handle({ a: 'admin.overview' }, { 'x-wb-token': 'unit-client-token' }, '127.0.0.1');
  assert.strictEqual(adminWithClient.statusCode, 401, 'client token must never authorize admin actions');
  const adminWrong = await t.handle({ a: 'admin.overview' }, { 'x-wb-admin': 'wrong' }, '127.0.0.1');
  assert.strictEqual(adminWrong.statusCode, 401);
  const clientWrong = await t.handle({ a: 'sync', fp: 'WB-' + 'a'.repeat(24), hardwareId: 'HW-' + 'b'.repeat(24) }, { 'x-wb-token': 'wrong' }, '127.0.0.1');
  assert.strictEqual(clientWrong.statusCode, 401);
  const badFp = await t.handle({ a: 'sync', fp: 'SD-123' }, { 'x-wb-token': 'unit-client-token' }, '127.0.0.1');
  assert.strictEqual(badFp.statusCode, 400);
  const unknown = await t.handle({ a: 'not-an-action' }, { 'x-wb-token': 'unit-client-token' }, '127.0.0.1');
  assert.strictEqual(unknown.statusCode, 400);
  console.log('whiteboard cloud logic tests: PASS');
})().catch((e) => { console.error(e); process.exit(1); });
