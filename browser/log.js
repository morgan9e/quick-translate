const $ = (id) => document.getElementById(id);

let entries = [];

const fmt = new Intl.DateTimeFormat(undefined, {
  month: 'short',
  day: 'numeric',
  hour: '2-digit',
  minute: '2-digit',
});

function el(tag, cls, text) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text) e.textContent = text;
  return e;
}

function render() {
  const q = $('search').value.trim().toLowerCase();
  const shown = q
    ? entries.filter((e) => [e.input, e.output, e.back].some((t) => t && t.toLowerCase().includes(q)))
    : entries;

  $('count').textContent = entries.length ? `(${entries.length})` : '';
  $('clear').disabled = entries.length === 0;
  $('empty').hidden = shown.length > 0;
  $('empty').textContent = entries.length ? 'Nothing matches.' : 'No translations yet.';

  $('list').replaceChildren(
    ...shown.map((e) => {
      const li = el('li', 'entry');
      li.append(el('div', 'meta', fmt.format(e.at) + (e.to ? ` · to ${e.to}` : '')));
      li.append(el('div', 'src', e.input));
      li.append(el('div', 'out', e.output));
      if (e.back) li.append(el('div', 'back', e.back));
      return li;
    })
  );
}

async function load() {
  entries = await getLog();
  render();
}

$('search').addEventListener('input', render);

$('clear').addEventListener('click', async () => {
  if (!confirm(`Delete all ${entries.length} translations from the log? This can't be undone.`)) return;
  await api.storage.local.remove('log');
});

api.storage.onChanged.addListener((changes, area) => {
  if (area === 'local' && changes.log) load();
});

load();
