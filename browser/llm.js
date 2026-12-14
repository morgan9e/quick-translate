function parseSSELine(line) {
  if (!line.startsWith('data:')) return null;
  const data = line.slice(5).trim();
  if (!data) return null;
  if (data === '[DONE]') return { done: true };
  let j;
  try {
    j = JSON.parse(data);
  } catch {
    return null;
  }
  if (j.error) throw new Error(j.error.message || JSON.stringify(j.error));
  const text = j.choices && j.choices[0] && j.choices[0].delta && j.choices[0].delta.content;
  return text ? { text } : null;
}

async function readSSE(body, onText) {
  const reader = body.getReader();
  const dec = new TextDecoder();
  let buf = '';
  let out = '';
  const handle = (line) => {
    const r = parseSSELine(line.replace(/\r$/, ''));
    if (!r) return false;
    if (r.done) return true;
    out += r.text;
    onText(out);
    return false;
  };
  for (;;) {
    const { value, done } = await reader.read();
    if (done) break;
    buf += dec.decode(value, { stream: true });
    let i;
    while ((i = buf.indexOf('\n')) >= 0) {
      const line = buf.slice(0, i);
      buf = buf.slice(i + 1);
      if (handle(line)) {
        reader.cancel().catch(() => {});
        return out;
      }
    }
  }
  buf += dec.decode();
  if (buf) handle(buf);
  return out;
}

async function chatTranslate({ baseUrl, apiKey, model, system, text, signal, onText }) {
  const base = baseUrl.replace(/\/+$/, '');
  const headers = { 'Content-Type': 'application/json' };
  if (apiKey) headers.Authorization = 'Bearer ' + apiKey;
  if (/^https:\/\/openrouter\.ai\//.test(base + '/')) headers['X-Title'] = 'Quick Translate';

  const res = await fetch(base + '/chat/completions', {
    method: 'POST',
    signal,
    headers,
    body: JSON.stringify({
      model,
      stream: true,
      messages: [
        { role: 'system', content: system },
        { role: 'user', content: text },
      ],
    }),
  });
  if (!res.ok) {
    let msg = res.status + ' ' + res.statusText;
    try {
      const j = await res.json();
      msg = (j.error && (j.error.message || j.error)) || j.message || msg;
    } catch {}
    const err = new Error(String(msg));
    err.status = res.status;
    throw err;
  }
  const ctype = res.headers.get('content-type') || '';
  if (!ctype.includes('text/event-stream')) {
    const j = await res.json();
    const out = (j.choices && j.choices[0] && j.choices[0].message && j.choices[0].message.content) || '';
    onText(out);
    return out;
  }
  return readSSE(res.body, onText);
}

async function listModels(baseUrl, apiKey) {
  const headers = apiKey ? { Authorization: 'Bearer ' + apiKey } : {};
  const res = await fetch(baseUrl.replace(/\/+$/, '') + '/models', { headers });
  if (!res.ok) return [];
  const j = await res.json();
  return (j.data || []).map((m) => m.id).filter(Boolean).sort();
}
