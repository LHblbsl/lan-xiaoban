'use strict';
/**
 * 蓝小板独立白板云端接口（CloudBase 云函数 / Node 18 / 零第三方依赖）
 * 只访问 wb_* 专属表。客户端口令与管理口令完全分离，管理动作必须用 X-WB-Admin，
 * 客户端内嵌的 X-WB-Token 永远不能调用 admin.*。
 */
const https = require('https');
const crypto = require('crypto');

const ENV_ID = process.env.ENV_ID || '';
const API_KEY = process.env.WB_API_KEY || process.env.API_KEY || '';
const CLIENT_TOKEN = process.env.WB_CLIENT_TOKEN || '';
const ADMIN_TOKEN = process.env.WB_ADMIN_TOKEN || '';
const HOST = ENV_ID + '.api.tcloudbasegateway.com';
const MAX_BODY_BYTES = 5.5 * 1024 * 1024;
const MAX_FEEDBACK_TEXT = 2000;
const MAX_FEEDBACK_PER_CALL = 6;
const MAX_IMAGES = 3;
const MAX_IMAGE_BYTES = 500 * 1024;
const MAX_IMAGE_TOTAL = 1024 * 1024;
const MAX_AUDIO_BYTES = 1280 * 1024;
const MAX_AUDIO_SECONDS = 40;
const MAX_CHAT_TEXT = 500;

class HttpError extends Error {
  constructor(status, message) { super(message); this.status = status; }
}

const CORS = {
  'access-control-allow-origin': '*',
  'access-control-allow-headers': 'content-type,x-wb-token,x-wb-admin',
  'access-control-allow-methods': 'POST,GET,OPTIONS'
};
const reply = (status, obj) => ({
  statusCode: status,
  headers: { 'content-type': 'application/json; charset=utf-8', 'cache-control': 'no-store' },
  body: JSON.stringify(obj)
});
const ok = (obj) => reply(200, obj);
const fail = (status, msg) => reply(status, { ok: false, error: msg });
function cnParts(d = new Date()) {
  const t = new Date(d.getTime() + 8 * 3600 * 1000);
  return { day: t.toISOString().slice(0, 10).replace(/-/g, ''), hour: t.toISOString().slice(11, 13) };
}
function str(v, max) { return String(v == null ? '' : v).replace(/\u0000/g, '').trim().slice(0, max); }
const safeId = (v) => { const s = String(v || ''); return /^[A-Za-z0-9_-]{8,96}$/.test(s) ? s : ''; };
const safeFp = (v) => { const s = String(v || ''); return /^WB-[a-f0-9]{24}$/.test(s) ? s : ''; };
const safeHardware = (v) => { const s = String(v || ''); return /^HW-[a-f0-9]{16,64}$/.test(s) ? s : ''; };
const safeVisibility = (v) => v === 'public' ? 'public' : 'private';
const clip = (v, n) => { const s = String(v || ''); return s.length <= n ? s : s.slice(0, n); };
function hash(s) { return crypto.createHash('sha256').update(String(s)).digest('hex'); }
function safeEq(a, b) {
  const x = Buffer.from(String(a || '')); const y = Buffer.from(String(b || ''));
  return x.length === y.length && x.length > 0 && crypto.timingSafeEqual(x, y);
}
function parseBody(x) {
  if (!x) return {};
  if (typeof x === 'object' && !Buffer.isBuffer(x)) return x;
  if (Buffer.isBuffer(x)) x = x.toString('utf8');
  try { const o = JSON.parse(String(x)); return o && typeof o === 'object' && !Array.isArray(o) ? o : {}; } catch { return {}; }
}
function clientIp(event, headers) {
  // 多级代理时客户端可以伪造 X-Forwarded-For 前面的项，只取网关追加的最后一项。
  const xff = String((headers && headers['x-forwarded-for']) || '').split(',').map(s => s.trim()).filter(Boolean);
  return str((event && event.requestContext && event.requestContext.sourceIp)
    || (headers && headers['x-real-ip'])
    || xff[xff.length - 1]
    || 'unknown', 100);
}

// ---------------- PostgreSQL/PostgREST（使用服务端 API Key，永不下发客户端） ----------------
function rest(method, path, body, prefer) {
  return new Promise((resolve, reject) => {
    if (!ENV_ID || !API_KEY) return reject(new Error('cloud env not configured'));
    const data = body === undefined ? null : Buffer.from(JSON.stringify(body), 'utf8');
    const headers = { Authorization: 'Bearer ' + API_KEY, Accept: 'application/json' };
    if (data) { headers['Content-Type'] = 'application/json'; headers['Content-Length'] = data.length; }
    if (prefer) headers.Prefer = prefer;
    const req = https.request({ host: HOST, path: '/v1/rdb/rest' + path, method, headers, timeout: 20000 }, (res) => {
      let raw = ''; res.setEncoding('utf8');
      res.on('data', (c) => { raw += c; });
      res.on('end', () => {
        let parsed = null; try { parsed = raw ? JSON.parse(raw) : null; } catch { }
        resolve({ status: res.statusCode || 0, body: parsed, raw, headers: res.headers || {} });
      });
    });
    req.on('timeout', () => req.destroy(new Error('database request timeout')));
    req.on('error', reject);
    if (data) req.write(data);
    req.end();
  });
}
const q = (v) => encodeURIComponent(String(v));
async function readRows(path) {
  const r = await rest('GET', path);
  if (r.status >= 300) throw new HttpError(502, 'database read failed (' + r.status + ')');
  return Array.isArray(r.body) ? r.body : [];
}
async function dbWrite(method, path, body, prefer) {
  const r = await rest(method, path, body, prefer);
  if (r.status >= 300) throw new HttpError(502, 'database write failed (' + r.status + ')');
  return r;
}

// ---------------- 输入清洗 / 附件硬上限 ----------------
function sanitizeInfo(raw) {
  const src = raw && typeof raw === 'object' ? raw : {};
  const out = {};
  const textFields = { model: 80, machine: 80, user: 80, os: 180, osBuild: 32, arch: 32, runtime: 32, cpu: 180, gpu: 180, screen: 160, culture: 32, timezone: 80, appVersion: 40, channel: 40, installDir: 240, firstSeen: 40, hardwareId: 80 };
  const numFields = { cpuCount: 1024, ramMb: 8388608, sessionCount: 1000000000 };
  for (const k of Object.keys(textFields)) if (src[k] != null) out[k] = str(src[k], textFields[k]);
  for (const k of Object.keys(numFields)) { const n = Number(src[k]); if (Number.isFinite(n) && n >= 0) out[k] = Math.min(numFields[k], Math.round(n)); }
  if (src.config && typeof src.config === 'object') {
    const c = src.config; const cfg = {};
    if (typeof c.startWithWindows === 'boolean') cfg.startWithWindows = c.startWithWindows;
    for (const k of ['toolbarScale', 'toolbarOpacity']) if (Number.isFinite(Number(c[k]))) cfg[k] = Math.max(0, Math.min(100, Number(c[k])));
    if (c.boardColor) cfg.boardColor = str(c.boardColor, 16);
    out.config = cfg;
  }
  return out;
}
function b64Clean(s) {
  const b64 = String(s || '').replace(/\s+/g, '');
  if (!b64 || b64.length > Math.ceil(MAX_AUDIO_BYTES / 3) * 4 + 8 || !/^[A-Za-z0-9+/]+={0,2}$/.test(b64)) return null;
  return b64;
}
function b64Bytes(b64) {
  const pad = (b64.match(/=+$/) || [''])[0].length;
  return Math.floor(b64.length * 3 / 4) - pad;
}
function pickImages(list) {
  if (list == null) return { list: [], provided: 0 };
  if (!Array.isArray(list) || list.length > MAX_IMAGES) return { list: [], provided: -1 };
  const out = []; let total = 0;
  for (let i = 0; i < list.length; i++) {
    const it = list[i] || {};
    const b64 = b64Clean(it.data); if (!b64) return { list: [], provided: -1 };
    const bytes = b64Bytes(b64); if (bytes < 100 || bytes > MAX_IMAGE_BYTES) return { list: [], provided: -1 };
    if (total + bytes > MAX_IMAGE_TOTAL) return { list: [], provided: -1 };
    let buf;
    try { buf = Buffer.from(b64, 'base64'); } catch { return { list: [], provided: -1 }; }
    let mime = '';
    if (buf.length >= 4 && buf[0] === 0xFF && buf[1] === 0xD8 && buf[2] === 0xFF) mime = 'image/jpeg';
    else if (buf.length >= 8 && buf.slice(0, 8).equals(Buffer.from([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))) mime = 'image/png';
    if (!mime) return { list: [], provided: -1 };
    total += buf.length;
    out.push({ kind: 'image', idx: i, name: str(it.name, 80) || ('screenshot-' + i + '.jpg'), mime, bytes: buf.length, seconds: 0, data: b64 });
  }
  return { list: out, provided: list.length };
}
function pickAudio(raw) {
  if (raw == null) return { item: null, bad: false };
  if (typeof raw !== 'object') return { item: null, bad: true };
  const b64 = b64Clean(raw.data); if (!b64) return { item: null, bad: true };
  const bytes = b64Bytes(b64); if (bytes > MAX_AUDIO_BYTES || bytes < 200) return { item: null, bad: true };
  let buf; try { buf = Buffer.from(b64, 'base64'); } catch { return { item: null, bad: true }; }
  if (buf.length > MAX_AUDIO_BYTES || buf.toString('ascii', 0, 4) !== 'RIFF' || buf.toString('ascii', 8, 12) !== 'WAVE') return { item: null, bad: true };
  let pos = 12, fmt = null, dataBytes = 0;
  while (pos + 8 <= buf.length) {
    const id = buf.toString('ascii', pos, pos + 4); const size = buf.readUInt32LE(pos + 4); const start = pos + 8;
    if (start + size > buf.length + 1) break;
    if (id === 'fmt ' && size >= 16) fmt = { format: buf.readUInt16LE(start), channels: buf.readUInt16LE(start + 2), rate: buf.readUInt32LE(start + 4), bits: buf.readUInt16LE(start + 14) };
    if (id === 'data') dataBytes = size;
    pos = start + size + (size & 1);
  }
  if (!fmt || fmt.format !== 1 || fmt.channels !== 1 || fmt.rate !== 16000 || fmt.bits !== 16 || dataBytes < 100) return { item: null, bad: true };
  const seconds = Math.ceil(dataBytes / (fmt.rate * fmt.channels * 2));
  if (seconds > MAX_AUDIO_SECONDS || dataBytes > fmt.rate * fmt.channels * 2 * MAX_AUDIO_SECONDS + 64) return { item: null, bad: true };
  return { item: { kind: 'audio', idx: 0, name: 'voice.wav', mime: 'audio/wav', bytes: buf.length, seconds, data: b64 }, bad: false };
}

// ---------------- 设置 / 配额 / 设备 ----------------
const SETTINGS_DEFAULT = { community_enabled: true, community_default_public: false, chat_per_hour: 3, chat_per_day: 30, feedback_per_day: 3 };
function normalizeSettings(v) {
  const s = Object.assign({}, SETTINGS_DEFAULT, v && typeof v === 'object' ? v : {});
  const intOr = (x, def) => {
    if (x === null || x === undefined || x === '') return def;
    const n = Number(x);
    return Number.isFinite(n) ? Math.round(n) : def;
  };
  return {
    community_enabled: s.community_enabled !== false,
    community_default_public: s.community_default_public === true,
    chat_per_hour: Math.max(1, Math.min(30, intOr(s.chat_per_hour, 3))),
    chat_per_day: Math.max(1, Math.min(200, intOr(s.chat_per_day, 30))),
    feedback_per_day: Math.max(1, Math.min(20, intOr(s.feedback_per_day, 3)))
  };
}
async function getSettings() {
  const rows = await readRows('/wb_settings?id=eq.community&select=value&limit=1');
  return normalizeSettings(rows[0] && rows[0].value);
}
function toClientSettings(s) {
  return { communityDefaultPublic: s.community_default_public, communityEnabled: s.community_enabled, chatPerHour: s.chat_per_hour, chatPerDay: s.chat_per_day, feedbackPerDay: s.feedback_per_day };
}
async function saveSettings(patch) {
  const cur = await getSettings();
  const next = normalizeSettings(Object.assign({}, cur, patch || {}));
  await dbWrite('POST', '/wb_settings', { id: 'community', value: next, updated_at: new Date().toISOString() }, 'resolution=merge-duplicates,return=minimal');
  return next;
}
function boolResult(body) {
  if (typeof body === 'boolean') return body;
  if (Array.isArray(body) && typeof body[0] === 'boolean') return body[0];
  if (body && typeof body === 'object') {
    if (typeof body.wb_take_rate_many === 'boolean') return body.wb_take_rate_many;
    if (typeof body.wb_take_rate === 'boolean') return body.wb_take_rate;
    for (const k of Object.keys(body)) if (typeof body[k] === 'boolean') return body[k];
  }
  return false;
}
async function takeRate(key, win, limit) {
  const r = await rest('POST', '/rpc/wb_take_rate', { p_key: clip(key, 120), p_win: clip(win, 32), p_limit: limit });
  if (r.status >= 300) throw new HttpError(502, 'rate limiter unavailable');
  return boolResult(r.body);
}
// 多个限流桶一次性原子占用：任一桶超限时整组回滚，不会出现只扣了部分额度的情况。
async function takeRates(entries) {
  const r = await rest('POST', '/rpc/wb_take_rate_many', {
    p_keys: entries.map(e => clip(e[0], 120)),
    p_wins: entries.map(e => clip(e[1], 32)),
    p_limits: entries.map(e => Math.max(0, Math.round(Number(e[2]) || 0)))
  });
  if (r.status === 404) {
    // 兼容尚未升级 schema 的旧库：退回逐桶调用旧函数（非原子）。
    for (const [k, w, lim] of entries) if (!(await takeRate(k, w, lim))) return false;
    return true;
  }
  if (r.status >= 300) throw new HttpError(502, 'rate limiter unavailable');
  return boolResult(r.body);
}
async function upsertDevice(fp, hardware, info) {
  const body = {
    fp, hardware_id: hardware || '', info, last_version: str(info.appVersion, 40),
    session_count: Math.max(0, Math.round(Number(info.sessionCount) || 0)), last_seen: new Date().toISOString()
  };
  await dbWrite('POST', '/wb_devices', body, 'resolution=merge-duplicates,return=minimal');
}

// ---------------- 客户端同步 ----------------
async function getFeedbackFor(fp) {
  const list = await readRows('/wb_feedback?fp=eq.' + q(fp) + '&select=id,kind,text,at,status,reply_count&order=at.desc&limit=30');
  if (!list.length) return [];
  const ids = list.map(x => safeId(x.id)).filter(Boolean);
  if (!ids.length) return [];
  const inIds = ids.join(',');
  const [media, replies] = await Promise.all([
    readRows('/wb_feedback_media?feedback_id=in.(' + inIds + ')&select=feedback_id,kind&limit=300'),
    readRows('/wb_replies?feedback_id=in.(' + inIds + ')&select=id,feedback_id,text,visibility,created_at&order=created_at.asc&limit=300')
  ]);
  const counts = {};
  for (const m of media) {
    const k = String(m.feedback_id); counts[k] = counts[k] || { image: 0, audio: 0 };
    if (m.kind in counts[k]) counts[k][m.kind]++;
  }
  const grouped = {};
  for (const r of replies) {
    const k = String(r.feedback_id); (grouped[k] = grouped[k] || []).push({ id: String(r.id), feedbackId: k, text: r.text, at: r.created_at, visibility: r.visibility });
  }
  return list.map(x => ({
    id: x.id, kind: x.kind || 'feedback', text: x.text || '', at: x.at, status: x.status || 'new', visibility: 'private',
    imageCount: (counts[x.id] && counts[x.id].image) || 0, hasAudio: !!(counts[x.id] && counts[x.id].audio),
    replies: grouped[x.id] || []
  }));
}
async function getCommunity(fp) {
  const pub = await readRows('/wb_chat_messages?visibility=eq.public&hidden=eq.false&select=id,fp,display_name,text,visibility,hidden,created_at&order=created_at.desc&limit=100');
  const own = await readRows('/wb_chat_messages?fp=eq.' + q(fp) + '&select=id,fp,display_name,text,visibility,hidden,created_at&order=created_at.desc&limit=50');
  const map = {};
  for (const m of own.concat(pub)) map[m.id] = m;
  return Object.values(map).sort((a, b) => String(a.created_at).localeCompare(String(b.created_at))).slice(-140).map(m => ({
    id: String(m.id), text: m.text, at: m.created_at, visibility: m.visibility, displayName: m.display_name || '用户',
    mine: m.fp === fp, deleted: m.hidden === true
  }));
}
async function sync(fp, hardware, body, ip) {
  const info = sanitizeInfo(body.info);
  await upsertDevice(fp, hardware, info); // 每次启动/同步都上传设备配置，和是否反馈无关
  const settings = await getSettings();
  const { day } = cnParts();
  const reports = Array.isArray(body.reports) ? body.reports.slice(0, MAX_FEEDBACK_PER_CALL) : [];
  const saved = [], rejected = [];
  for (const rep of reports) {
    const id = safeId(rep && rep.id); if (!id) { rejected.push({ id: '', why: 'bad_id' }); continue; }
    const inImages = rep.images == null ? [] : rep.images;
    const images = pickImages(inImages);
    const audio = pickAudio(rep.audio);
    if ((images.provided && images.list.length !== images.provided) || audio.bad) { rejected.push({ id, why: 'attachment_limits' }); continue; }
    const doc = {
      id, fp, kind: ['feedback', 'bug', 'crash', 'install'].includes(rep.kind) ? rep.kind : 'feedback',
      text: str(rep.text, MAX_FEEDBACK_TEXT), contact: rep.contact ? str(rep.contact, 120) : null,
      app_version: str(rep.appVersion || info.appVersion || '', 40), at: new Date().toISOString()
    };
    if (!doc.text && !images.list.length && !audio.item) { rejected.push({ id, why: 'empty' }); continue; }
    const ipKey = hash((ADMIN_TOKEN || 'wb') + '|' + ip);
    const ratesOk = await takeRates([
      ['feedback:fp:' + fp, day, settings.feedback_per_day],
      ['feedback:ip:' + ipKey, day, Math.max(12, settings.feedback_per_day * 8)]
    ]);
    if (!ratesOk) {
      let why = 'quota';
      try {
        const rate = await readRows('/wb_rate?k=eq.' + q('feedback:fp:' + fp) + '&win=eq.' + q(day) + '&select=n&limit=1');
        if (Number((rate[0] && rate[0].n) || 0) < settings.feedback_per_day) why = 'ip_quota';
      } catch { }
      rejected.push({ id, why }); continue;
    }
    const r = await rest('POST', '/wb_feedback', doc, 'return=minimal');
    if (r.status === 409) {
      const ex = await readRows('/wb_feedback?id=eq.' + q(id) + '&select=fp&limit=1');
      if (ex[0] && ex[0].fp === fp) { saved.push(id); continue; }
      rejected.push({ id, why: 'duplicate' }); continue;
    }
    if (r.status >= 300) { rejected.push({ id, why: 'db' }); continue; }
    try {
      const media = images.list.concat(audio.item ? [audio.item] : []);
      for (const m of media) await dbWrite('POST', '/wb_feedback_media', Object.assign({ feedback_id: id }, m), 'return=minimal');
    } catch (e) {
      await rest('DELETE', '/wb_feedback?id=eq.' + q(id));
      rejected.push({ id, why: 'media_db' }); continue;
    }
    saved.push(id);
  }
  let normalLeft = -1;
  try {
    const rate = await readRows('/wb_rate?k=eq.' + q('feedback:fp:' + fp) + '&win=eq.' + q(day) + '&select=n&limit=1');
    normalLeft = Math.max(0, settings.feedback_per_day - Number((rate[0] && rate[0].n) || 0));
  } catch { }
  const [feedback, messages, announcements, items] = await Promise.all([
    getFeedbackFor(fp), getCommunity(fp),
    readRows('/wb_announcements?enabled=eq.true&select=id,title,body,pinned,created_at,updated_at&order=pinned.desc,created_at.desc&limit=20'),
    readRows('/wb_replies?feedback_id=is.null&visibility=eq.public&select=id,text,visibility,created_at&order=created_at.desc&limit=20')
  ]);
  return ok({
    ok: true, saved, rejected, normalLeft,
    items: items.map(r => ({ id: String(r.id), text: r.text, at: r.created_at, visibility: 'public', feedbackId: null })),
    feedback, messages, settings: toClientSettings(settings),
    announcements: announcements.map(a => ({ id: a.id, title: a.title, body: a.body, pinned: !!a.pinned, at: a.updated_at || a.created_at }))
  });
}

async function communityPost(fp, hardware, body, ip) {
  const settings = await getSettings();
  if (!settings.community_enabled) return ok({ ok: false, message: '白板社区暂时关闭，可以通过「用户反馈」留言。' });
  const text = str(body.text, MAX_CHAT_TEXT + 1);
  if (!text) return ok({ ok: false, message: '消息不能为空。' });
  if (text.length > MAX_CHAT_TEXT) return ok({ ok: false, message: '消息最多 500 个字。' });
  await upsertDevice(fp, hardware, sanitizeInfo(body.info));
  const { day, hour } = cnParts();
  const ipHash = hash((ADMIN_TOKEN || 'wb') + '|' + ip);
  const windows = [
    ['chat:fp:' + fp, day + hour, settings.chat_per_hour, `每小时最多发 ${settings.chat_per_hour} 条消息`],
    ['chat:fp:day:' + fp, day, settings.chat_per_day, `今天最多发 ${settings.chat_per_day} 条消息`],
    ['chat:ip:' + ipHash, day + hour, Math.max(20, settings.chat_per_hour * 10), '当前网络发言太频繁'],
    ['chat:ip:day:' + ipHash, day, Math.max(100, settings.chat_per_day * 10), '当前网络今天发言已达上限']
  ];
  if (!(await takeRates(windows.map(w => [w[0], w[1], w[2]])))) {
    let msg = '操作太频繁';
    try {
      const keys = windows.map(w => w[0]);
      const rows = await readRows('/wb_rate?k=in.(' + keys.map(q).join(',') + ')&select=k,win,n');
      const hit = windows.find(w => rows.some(x => x.k === w[0] && x.win === w[1] && Number(x.n) >= w[2]));
      if (hit) msg = hit[3];
    } catch { }
    return ok({ ok: false, message: msg + '，请稍后再试。' });
  }
  const isPublic = settings.community_default_public;
  const doc = {
    id: crypto.randomUUID(), fp, display_name: '用户-' + fp.slice(-4), text,
    visibility: isPublic ? 'public' : 'private', hidden: false, created_at: new Date().toISOString()
  };
  await dbWrite('POST', '/wb_chat_messages', doc, 'return=minimal');
  return ok({
    ok: true, message: isPublic ? '已公开发布到白板社区。' : '已发送给管理员；默认不公开，管理员审核后可以选择公开。',
    item: { id: doc.id, text, at: doc.created_at, visibility: doc.visibility, displayName: doc.display_name, mine: true, deleted: false }
  });
}

// ---------------- 独立更新通道 ----------------
function versionParts(v) { return String(v || '').replace(/^v/i, '').split(/[.\-_ ]+/).filter(Boolean); }
function parseVersion(v) {
  const s = String(v || '').trim().replace(/^v/i, '');
  const m = s.match(/^(\d+(?:[._-]\d+)*)(.*)$/);
  if (!m) return null;
  return { nums: m[1].split(/[._-]/).map(Number), pre: m[2].replace(/^[._-]+/, '') };
}
function comparePre(a, b) {
  if (!a && !b) return 0;
  if (!a) return 1;  // 正式版高于同号的预发布版
  if (!b) return -1;
  const x = a.split(/[._-]+/).filter(Boolean), y = b.split(/[._-]+/).filter(Boolean);
  for (let i = 0; i < Math.max(x.length, y.length); i++) {
    const p = x[i], s = y[i];
    if (p === undefined) return -1;
    if (s === undefined) return 1;
    const pn = /^\d+$/.test(p), sn = /^\d+$/.test(s);
    if (pn && sn) { const d = Number(p) - Number(s); if (d) return d < 0 ? -1 : 1; }
    else if (pn !== sn) return pn ? -1 : 1;
    else { const d = p.localeCompare(s); if (d) return d < 0 ? -1 : 1; }
  }
  return 0;
}
function compareVersion(a, b) {
  const x = parseVersion(a), y = parseVersion(b);
  if (!x || !y) {
    const d = String(a || '').localeCompare(String(b || ''));
    return d < 0 ? -1 : d > 0 ? 1 : 0;
  }
  for (let i = 0; i < Math.max(x.nums.length, y.nums.length); i++) {
    const d = (x.nums[i] || 0) - (y.nums[i] || 0);
    if (d) return d < 0 ? -1 : 1;
  }
  return comparePre(x.pre, y.pre);
}
async function updateCheck(body) {
  const current = str(body.version, 40) || '0.0.0';
  const rows = await readRows('/wb_releases?enabled=eq.true&select=id,version,url,sha256,size,notes,published_at&order=published_at.desc&limit=20');
  let best = null;
  for (const r of rows) {
    if (!/^https:\/\/[^\s]+$/i.test(String(r.url || '')) || !/^[a-f0-9]{64}$/i.test(String(r.sha256 || ''))) continue;
    if (compareVersion(r.version, current) > 0 && (!best || compareVersion(r.version, best.version) > 0)) best = r;
  }
  return ok({ ok: true, release: best ? { id: best.id, version: best.version, url: best.url, sha256: best.sha256, size: Number(best.size || 0), notes: best.notes || '' } : null });
}

// ---------------- 管理端（只接受 X-WB-Admin，客户端口令无效） ----------------
function adminRowFeedback(r) { return { id: r.id, fp: r.fp, kind: r.kind, text: r.text, contact: r.contact, appVersion: r.app_version, at: r.at, status: r.status, priority: r.priority, notes: r.notes, replyCount: r.reply_count || 0 }; }
async function admin(sub, body) {
  if (sub === 'overview') {
    const [devices, feedback, chat, anns, settings, rels] = await Promise.all([
      readRows('/wb_devices?select=fp,last_seen,last_version&order=last_seen.desc&limit=2000'),
      readRows('/wb_feedback?select=id,status,at&order=at.desc&limit=2000'),
      readRows('/wb_chat_messages?select=id,visibility,hidden,created_at&order=created_at.desc&limit=2000'),
      readRows('/wb_announcements?select=id,title,enabled&limit=500'),
      getSettings(), readRows('/wb_releases?select=id,version,enabled&limit=100')
    ]);
    const byStatus = {}; feedback.forEach(f => { byStatus[f.status || 'new'] = (byStatus[f.status || 'new'] || 0) + 1; });
    return ok({ ok: true, devices: devices.length, feedback: { total: feedback.length, byStatus }, community: { total: chat.length, public: chat.filter(x => x.visibility === 'public' && !x.hidden).length, hidden: chat.filter(x => x.hidden).length }, announcements: anns.length, releases: rels.length, settings: Object.assign({}, settings, toClientSettings(settings)) });
  }
  if (sub === 'devices') {
    const dv = await readRows('/wb_devices?select=*&order=last_seen.desc&limit=1000');
    const fb = await readRows('/wb_feedback?select=fp,status&limit=5000');
    const counts = {}; fb.forEach(x => { counts[x.fp] = counts[x.fp] || { total: 0, open: 0 }; counts[x.fp].total++; if (!['done', 'closed'].includes(x.status)) counts[x.fp].open++; });
    return ok({ ok: true, items: dv.map(d => ({ fp: d.fp, hardwareId: d.hardware_id, info: d.info || {}, version: d.last_version, sessionCount: d.session_count, firstSeen: d.first_seen, lastSeen: d.last_seen, feedbackCount: (counts[d.fp] && counts[d.fp].total) || 0, openFeedback: (counts[d.fp] && counts[d.fp].open) || 0 })) });
  }
  if (sub === 'feedback.list') {
    const f = [];
    if (body.status && body.status !== 'all') f.push('status=eq.' + q(body.status));
    const kw = str(body.q, 60).replace(/[,()*%]/g, ' ').trim();
    if (kw) f.push('text=ilike.*' + q(kw) + '*');
    const path = '/wb_feedback?select=id,fp,kind,text,contact,app_version,at,status,priority,notes,reply_count&order=at.desc&limit=200' + (f.length ? '&' + f.join('&') : '');
    const rows = await readRows(path);
    const media = await readRows('/wb_feedback_media?select=feedback_id,kind,bytes&limit=2000');
    const agg = {}; media.forEach(m => { (agg[m.feedback_id] = agg[m.feedback_id] || []).push(m.kind); });
    return ok({ ok: true, items: rows.map(r => Object.assign(adminRowFeedback(r), { media: agg[r.id] || [] })) });
  }
  if (sub === 'feedback.get') {
    const id = safeId(body.id); if (!id) throw new HttpError(400, 'bad id');
    const rows = await readRows('/wb_feedback?id=eq.' + q(id) + '&select=*&limit=1'); if (!rows.length) throw new HttpError(404, 'feedback not found');
    const [replies, media] = await Promise.all([
      readRows('/wb_replies?feedback_id=eq.' + q(id) + '&select=*&order=created_at.asc&limit=200'),
      readRows('/wb_feedback_media?feedback_id=eq.' + q(id) + '&select=kind,idx,name,mime,bytes,seconds,data&order=kind.asc,idx.asc&limit=20')
    ]);
    return ok({ ok: true, item: adminRowFeedback(rows[0]), replies: replies.map(r => ({ id: r.id, text: r.text, visibility: r.visibility, at: r.created_at })), media });
  }
  if (sub === 'feedback.update') {
    const id = safeId(body.id); if (!id) throw new HttpError(400, 'bad id');
    const patch = { updated_at: new Date().toISOString() };
    if (['new', 'open', 'wip', 'done', 'closed'].includes(body.status)) patch.status = body.status;
    if (['normal', 'high', 'urgent'].includes(body.priority)) patch.priority = body.priority;
    if (typeof body.notes === 'string') patch.notes = str(body.notes, 4000);
    await dbWrite('PATCH', '/wb_feedback?id=eq.' + q(id), patch);
    return ok({ ok: true });
  }
  if (sub === 'feedback.delete') {
    const id = safeId(body.id); if (!id) throw new HttpError(400, 'bad id');
    await dbWrite('DELETE', '/wb_feedback?id=eq.' + q(id));
    return ok({ ok: true });
  }
  if (sub === 'reply') {
    const id = safeId(body.id); const text = str(body.text, 5000); if (!id || !text) throw new HttpError(400, 'id and text required');
    const f = await readRows('/wb_feedback?id=eq.' + q(id) + '&select=id,fp,reply_count&limit=1'); if (!f.length) throw new HttpError(404, 'feedback not found');
    const pub = body.visibility === 'public';
    await dbWrite('POST', '/wb_replies', { fp: pub ? null : f[0].fp, feedback_id: id, text, visibility: pub ? 'public' : 'private', created_at: new Date().toISOString() }, 'return=minimal');
    const patch = { reply_count: Math.max(0, Number(f[0].reply_count || 0)) + 1, updated_at: new Date().toISOString() };
    if (!body.keepStatus) patch.status = 'done';
    await dbWrite('PATCH', '/wb_feedback?id=eq.' + q(id), patch);
    return ok({ ok: true });
  }
  if (sub === 'community.list') {
    const rows = await readRows('/wb_chat_messages?select=*&order=created_at.desc&limit=300');
    return ok({ ok: true, items: rows.map(m => ({ id: m.id, fp: m.fp, displayName: m.display_name, text: m.text, visibility: m.visibility, hidden: m.hidden, at: m.created_at })) });
  }
  if (sub === 'community.delete' || sub === 'community.restore') {
    const id = safeId(body.id); if (!id) throw new HttpError(400, 'bad id');
    await dbWrite('PATCH', '/wb_chat_messages?id=eq.' + q(id), { hidden: sub === 'community.delete', updated_at: new Date().toISOString() });
    return ok({ ok: true });
  }
  if (sub === 'community.visibility') {
    const id = safeId(body.id); if (!id) throw new HttpError(400, 'bad id');
    await dbWrite('PATCH', '/wb_chat_messages?id=eq.' + q(id), { visibility: safeVisibility(body.visibility), updated_at: new Date().toISOString() });
    return ok({ ok: true });
  }
  if (sub === 'settings.save') {
    const s = body.settings || {};
    const patch = {};
    if (typeof s.communityEnabled === 'boolean') patch.community_enabled = s.communityEnabled;
    if (typeof s.communityDefaultPublic === 'boolean') patch.community_default_public = s.communityDefaultPublic;
    for (const [from, to] of [['chatPerHour', 'chat_per_hour'], ['chatPerDay', 'chat_per_day'], ['feedbackPerDay', 'feedback_per_day']]) {
      if (s[from] == null || s[from] === '') continue;
      if (Number.isFinite(Number(s[from]))) patch[to] = Number(s[from]);
    }
    const next = await saveSettings(patch);
    return ok({ ok: true, settings: Object.assign({}, next, toClientSettings(next)) });
  }
  if (sub === 'ann.list') {
    return ok({ ok: true, items: await readRows('/wb_announcements?select=*&order=pinned.desc,updated_at.desc&limit=200') });
  }
  if (sub === 'ann.save') {
    const a = body.ann || {}; const title = str(a.title, 120), txt = str(a.body, 4000);
    if (!title || !txt) throw new HttpError(400, '公告标题和正文不能为空');
    const now = new Date().toISOString();
    const doc = { id: safeId(a.id) || ('ann-' + Date.now().toString(36) + '-' + crypto.randomBytes(3).toString('hex')), title, body: txt, pinned: a.pinned === true, enabled: a.enabled !== false, updated_at: now };
    const r = await dbWrite('POST', '/wb_announcements', doc, 'resolution=merge-duplicates,return=representation');
    return ok({ ok: true, item: (r.body && r.body[0]) || doc });
  }
  if (sub === 'ann.delete') {
    const id = safeId(body.id); if (!id) throw new HttpError(400, 'bad id'); await dbWrite('DELETE', '/wb_announcements?id=eq.' + q(id)); return ok({ ok: true });
  }
  if (sub === 'releases.list') return ok({ ok: true, items: await readRows('/wb_releases?select=*&order=published_at.desc&limit=100') });
  if (sub === 'release.save') {
    const r0 = body.release || {}; const version = str(r0.version, 32), url = str(r0.url, 600), sha = str(r0.sha256, 64).toLowerCase();
    if (!version || !/^\d+(\.\d+){1,3}([-._][A-Za-z0-9]+)*$/.test(version)) throw new HttpError(400, '版本号格式错误');
    if (!/^https:\/\/[^\s]+$/i.test(url)) throw new HttpError(400, '下载地址必须为 HTTPS');
    if (!/^[a-f0-9]{64}$/.test(sha)) throw new HttpError(400, 'SHA256 必须为 64 位十六进制');
    const size = Math.max(0, Math.min(600 * 1024 * 1024, Math.round(Number(r0.size) || 0)));
    const id = safeId(r0.id) || ('rel-' + Date.now().toString(36) + '-' + crypto.randomBytes(3).toString('hex'));
    let publishedAt = '';
    if (r0.publishedAt != null && String(r0.publishedAt).trim() !== '') {
      const ts = new Date(String(r0.publishedAt));
      if (Number.isNaN(ts.getTime())) throw new HttpError(400, '发布时间格式错误');
      publishedAt = ts.toISOString();
    } else if (safeId(r0.id)) {
      try {
        const ex = await readRows('/wb_releases?id=eq.' + q(id) + '&select=published_at&limit=1');
        if (ex[0] && ex[0].published_at) publishedAt = new Date(ex[0].published_at).toISOString();
      } catch { }
    }
    if (!publishedAt) publishedAt = new Date().toISOString();
    const doc = { id, version, url, sha256: sha, size, notes: str(r0.notes, 4000), enabled: r0.enabled !== false, published_at: publishedAt };
    const r = await dbWrite('POST', '/wb_releases', doc, 'resolution=merge-duplicates,return=representation');
    return ok({ ok: true, item: (r.body && r.body[0]) || doc });
  }
  if (sub === 'release.delete') { const id = safeId(body.id); if (!id) throw new HttpError(400, 'bad id'); await dbWrite('DELETE', '/wb_releases?id=eq.' + q(id)); return ok({ ok: true }); }
  throw new HttpError(400, 'unknown admin action: ' + sub);
}

async function handle(body, headers, ip) {
  const action = String(body.a || 'sync');
  const h = headers || {};
  if (action === 'health') return ok({ ok: true, service: 'whiteboard', configured: !!(ENV_ID && API_KEY && CLIENT_TOKEN && ADMIN_TOKEN), at: Date.now() });
  if (!CLIENT_TOKEN || !ADMIN_TOKEN) return fail(500, 'cloud token not configured');
  if (action.indexOf('admin.') === 0) {
    if (!safeEq(h['x-wb-admin'] || '', ADMIN_TOKEN)) return fail(401, 'admin authorization required');
    if (!API_KEY || !ENV_ID) return fail(500, 'cloud database not configured');
    return admin(action.slice(6), body);
  }
  if (!safeEq(h['x-wb-token'] || '', CLIENT_TOKEN)) return fail(401, 'bad client token');
  if (!API_KEY || !ENV_ID) return fail(500, 'cloud database not configured');
  if (action === 'sync') {
    const fp = safeFp(body.fp), hardware = safeHardware(body.hardwareId);
    if (!fp || !hardware) return fail(400, 'valid device fingerprint required');
    return sync(fp, hardware, body, ip);
  }
  if (action === 'community.post') {
    const fp = safeFp(body.fp), hardware = safeHardware(body.hardwareId);
    if (!fp || !hardware) return fail(400, 'valid device fingerprint required');
    return communityPost(fp, hardware, body, ip);
  }
  if (action === 'update.check') return updateCheck(body);
  return fail(400, 'unknown action');
}

function eventHeaders(event) {
  const out = {};
  const h = (event && event.headers) || {};
  for (const k of Object.keys(h)) out[String(k).toLowerCase()] = h[k];
  return out;
}
exports.main = async (event) => {
  try {
    const raw = event && event.body;
    const size = raw == null ? 0 : (typeof raw === 'string' ? Buffer.byteLength(raw) : Buffer.byteLength(JSON.stringify(raw)));
    if (size > MAX_BODY_BYTES) return fail(413, 'request body too large');
    const body = parseBody(raw || event);
    const headers = eventHeaders(event);
    const ip = clientIp(event, headers);
    return await handle(body, headers, ip);
  } catch (e) {
    console.error('[whiteboard] error', e && (e.stack || e.message || e));
    return e instanceof HttpError ? fail(e.status, e.message) : fail(500, 'server error');
  }
};

function startServer() {
  const http = require('http');
  const send = (res, out) => {
    res.writeHead(out.statusCode || 200, Object.assign({}, out.headers, CORS));
    res.end(out.body || '{}');
  };
  http.createServer((req, res) => {
    const url = (req.url || '/').split('?')[0];
    if (req.method === 'OPTIONS') { res.writeHead(204, CORS); res.end(); return; }
    if (req.method === 'GET' && (url === '/' || url === '/health' || url === '/whiteboard/health')) {
      handle({ a: 'health' }, {}, '').then(out => send(res, out));
      return;
    }
    if (req.method !== 'POST') { res.writeHead(405, CORS); res.end(); return; }
    let raw = ''; let tooBig = false;
    req.on('data', (c) => { if (tooBig) return; raw += c; if (Buffer.byteLength(raw) > MAX_BODY_BYTES) { tooBig = true; raw = ''; } });
    req.on('end', async () => {
      if (tooBig) { send(res, fail(413, 'request body too large')); return; }
      try {
        const headers = {}; for (const k of Object.keys(req.headers)) headers[k.toLowerCase()] = req.headers[k];
        const event = { headers, requestContext: { sourceIp: clientIp({ headers }, headers) }, body: raw };
        const out = await exports.main(event);
        send(res, out);
      } catch (e) { console.error(e); res.writeHead(500, CORS); res.end(JSON.stringify({ ok: false, error: 'server error' })); }
    });
  }).listen(9000, '0.0.0.0', () => console.log('[whiteboard] http server on :9000'));
}
if (require.main === module) startServer();

exports._test = { sanitizeInfo, pickImages, pickAudio, b64Clean, b64Bytes, normalizeSettings, safeFp, safeHardware, compareVersion, versionParts, handle };
