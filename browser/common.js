const api = globalThis.browser ?? globalThis.chrome;

const DEFAULT_PROMPT =
  "You are a translator. Translate the user's message into {to}. Keep the meaning, tone, slang, " +
  'emoji and formatting (Discord markdown, mentions, links, code), and make it read like a natural ' +
  'chat message. Output only the translation, with no notes or quotes.';

const DEFAULTS = {
  baseUrl: 'https://openrouter.ai/api/v1',
  apiKey: '',
  model: 'anthropic/claude-opus-5.5',
  mine: 'Korean',
  theirs: 'Chinese',
  prompt: DEFAULT_PROMPT,
  autoPaste: true,
  autoCopy: true,
  backCheck: true,
  keepLog: true,
};

const LOG_MAX = 1000;

async function getLog() {
  const { log } = await api.storage.local.get('log');
  return Array.isArray(log) ? log : [];
}

async function addLog(entry) {
  const id = Date.now() + Math.random().toString(36).slice(2, 6);
  const log = await getLog();
  log.unshift({ id, at: Date.now(), ...entry });
  await api.storage.local.set({ log: log.slice(0, LOG_MAX) });
  return id;
}

async function updateLog(id, patch) {
  const log = await getLog();
  const item = log.find((e) => e.id === id);
  if (!item) return;
  Object.assign(item, patch);
  await api.storage.local.set({ log });
}

async function loadCfg() {
  const { cfg } = await api.storage.local.get('cfg');
  const merged = { ...DEFAULTS, ...(cfg || {}) };
  if (!merged.prompt.includes('{to}')) merged.prompt = DEFAULT_PROMPT;
  return merged;
}

function fillPrompt(cfg, to) {
  return cfg.prompt.replaceAll('{to}', to).replaceAll('{mine}', cfg.mine).replaceAll('{theirs}', cfg.theirs);
}


const SCRIPTS = {
  hangul: /\p{Script=Hangul}/u,
  han: /\p{Script=Han}/u,
  cyrillic: /\p{Script=Cyrillic}/u,
  arabic: /\p{Script=Arabic}/u,
  hebrew: /\p{Script=Hebrew}/u,
  thai: /\p{Script=Thai}/u,
  greek: /\p{Script=Greek}/u,
  devanagari: /\p{Script=Devanagari}/u,
};
const KANA = /[\p{Script=Hiragana}\p{Script=Katakana}]/u;

const LANG_SCRIPT = [
  [/korean|한글/i, 'hangul'],
  [/japanese|日本/i, 'kana'],
  [/chinese|mandarin|cantonese|中文|汉语|漢語/i, 'han'],
  [/russian|ukrainian|belarusian|bulgarian|serbian|kazakh/i, 'cyrillic'],
  [/arabic|persian|farsi|urdu/i, 'arabic'],
  [/hebrew/i, 'hebrew'],
  [/thai/i, 'thai'],
  [/greek/i, 'greek'],
  [/hindi|marathi|nepali/i, 'devanagari'],
];

function langScript(name) {
  for (const [re, script] of LANG_SCRIPT) if (re.test(name)) return script;
  return null;
}

function textScript(text) {
  if (KANA.test(text)) return 'kana';
  const counts = {};
  for (const ch of text) {
    for (const [script, re] of Object.entries(SCRIPTS)) {
      if (re.test(ch)) {
        counts[script] = (counts[script] || 0) + 1;
        break;
      }
    }
  }
  let best = null;
  let most = 0;
  for (const [script, n] of Object.entries(counts)) {
    if (n > most) {
      best = script;
      most = n;
    }
  }
  return best;
}

function direction(cfg, text) {
  const mineScript = langScript(cfg.mine);
  if (mineScript) return textScript(text) === mineScript ? 'out' : 'in';
  const theirsScript = langScript(cfg.theirs);
  if (theirsScript) return textScript(text) === theirsScript ? 'in' : 'out';
  return null;
}

function isOpenRouter(baseUrl) {
  try {
    return new URL(baseUrl).hostname === 'openrouter.ai';
  } catch {
    return false;
  }
}

function apiOrigin(baseUrl) {
  const u = new URL(baseUrl);
  return `${u.protocol}//${u.hostname}/*`;
}
