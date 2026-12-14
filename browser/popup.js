const $ = (id) => document.getElementById(id);
const MAX_AUTO = 5000;
const MAX_BOX = 200;

function looksSecretOrLink(text) {
  return /^[\x21-\x7e]+$/.test(text);
}

let cfg = null;
let ctl = null;
let lastText = '';

const input = $('input');
const output = $('output');
const back = $('back');

function grow(el) {
  el.style.height = 'auto';
  el.style.height = Math.min(el.scrollHeight + 2, MAX_BOX) + 'px';
}

function setOutput(text) {
  output.value = text;
  grow(output);
}

function setBack(text, pending) {
  back.hidden = !text && !pending;
  back.textContent = text || '…';
  back.classList.toggle('pending', !!pending && !text);
}

function setStatus(msg, kind, withSettingsLink) {
  const el = $('status');
  el.className = 'status' + (kind ? ' ' + kind : '');
  el.textContent = msg || '';
  if (withSettingsLink) {
    const a = document.createElement('a');
    a.href = '#';
    a.textContent = 'Open settings';
    a.addEventListener('click', (e) => {
      e.preventDefault();
      api.runtime.openOptionsPage();
      window.close();
    });
    el.append(' ', a);
  }
}

async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {}
  const ta = document.createElement('textarea');
  ta.value = text;
  document.body.appendChild(ta);
  ta.select();
  const ok = document.execCommand('copy');
  ta.remove();
  return ok;
}

function request(text, to, signal, onText) {
  return chatTranslate({
    baseUrl: cfg.baseUrl,
    apiKey: cfg.apiKey,
    model: cfg.model,
    system: fillPrompt(cfg, to),
    text,
    signal,
    onText,
  });
}

async function translate() {
  const text = input.value.trim();
  if (!text || !cfg) return;
  lastText = text;
  if (!cfg.apiKey && isOpenRouter(cfg.baseUrl)) {
    setStatus('Add your API key first.', 'err', true);
    return;
  }
  if (ctl) ctl.abort();
  const my = (ctl = new AbortController());
  const live = () => ctl === my;

  const dir = direction(cfg, text);
  const to =
    dir === 'out'
      ? cfg.theirs
      : dir === 'in'
        ? cfg.mine
        : `${cfg.mine} (if it is already in ${cfg.mine}, translate it into ${cfg.theirs} instead)`;
  const checkBack = dir === 'out' && cfg.backCheck;

  setOutput('');
  setBack('', false);
  setStatus('Translating…');
  try {
    const result = await request(text, to, my.signal, (t) => live() && setOutput(t));
    if (!live()) return;
    if (!result) {
      setStatus('The model returned nothing.', 'err');
      return;
    }
    const last = { input: text, output: result, back: '' };
    await api.storage.session.set({ last });
    const logId = cfg.keepLog
      ? await addLog({ input: text, output: result, to: dir === 'out' ? cfg.theirs : cfg.mine, model: cfg.model })
      : null;

    let copied = false;
    if (cfg.autoCopy) {
      copied = await copyText(result);
      if (!copied) setStatus("Couldn't copy. Select the output and press Ctrl+C.", 'err');
    }
    const done = () => (copied ? setStatus('Copied', 'ok') : cfg.autoCopy ? null : setStatus(''));

    if (checkBack) {
      if (copied) setStatus('Copied · checking…', 'ok');
      setBack('', true);
      try {
        last.back = await request(result, cfg.mine, my.signal, (t) => live() && setBack(t, true));
        if (!live()) return;
        setBack(last.back, false);
        await api.storage.session.set({ last });
        if (logId && last.back) await updateLog(logId, { back: last.back });
      } catch (e) {
        if (my.signal.aborted) return;
        setBack('', false);
      }
    }
    done();
  } catch (e) {
    if (my.signal.aborted) return;
    lastText = '';
    const msg = (e && e.message) || String(e);
    const network = /NetworkError|Failed to fetch/i.test(msg);
    const auth = e.status === 401 || e.status === 403;
    setStatus(network ? "Can't reach the API." : msg, 'err', network || auth);
  }
}

input.addEventListener('input', () => grow(input));
input.addEventListener('paste', () => setTimeout(() => {
  grow(input);
  translate();
}, 0));
input.addEventListener('keydown', (e) => {
  if (e.key === 'Enter' && !e.shiftKey && !e.isComposing && e.keyCode !== 229) {
    e.preventDefault();
    translate();
  }
});
output.addEventListener('focus', () => {
  const text = input.value.trim();
  if (text && text !== lastText) translate();
});

function restore(last) {
  lastText = last.input;
  input.value = last.input;
  setOutput(last.output);
  setBack(last.back || '', false);
}

(async () => {
  cfg = await loadCfg();
  const { last } = await api.storage.session.get('last');

  let clip = '';
  if (cfg.autoPaste) {
    try {
      clip = (await navigator.clipboard.readText()).trim();
    } catch {}
    if (looksSecretOrLink(clip)) clip = '';
  }

  if (clip && last && (clip === last.input || clip === last.output)) {
    restore(last);
  } else if (clip && clip.length <= MAX_AUTO) {
    input.value = clip;
    translate();
  } else if (last) {
    restore(last);
  }

  grow(input);
  if (!cfg.apiKey && isOpenRouter(cfg.baseUrl)) setStatus('Add your API key first.', 'err', true);
  input.focus();
  input.select();
})();
