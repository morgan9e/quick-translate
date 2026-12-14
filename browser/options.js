const $ = (id) => document.getElementById(id);
const TEXT_FIELDS = ['baseUrl', 'apiKey', 'model', 'mine', 'theirs', 'prompt'];
const CHECKS = ['autoPaste', 'autoCopy', 'backCheck', 'keepLog'];

let cfg = null;
let modelsFor = '';

function setStatus(msg, kind) {
  const el = $('status');
  el.textContent = msg || '';
  el.className = 'status' + (kind ? ' ' + kind : '');
}

function render() {
  for (const f of TEXT_FIELDS) $(f).value = cfg[f];
  for (const f of CHECKS) $(f).checked = cfg[f];
}

async function loadModelList() {
  const base = $('baseUrl').value.trim();
  if (!base || base === modelsFor) return;
  modelsFor = base;
  try {
    const ids = await listModels(base, $('apiKey').value.trim());
    $('models').replaceChildren(...ids.map((id) => Object.assign(document.createElement('option'), { value: id })));
  } catch {
    modelsFor = '';
  }
}

$('baseUrl').addEventListener('change', loadModelList);
$('resetPrompt').addEventListener('click', () => ($('prompt').value = DEFAULT_PROMPT));

$('form').addEventListener('submit', (e) => {
  e.preventDefault();
  const next = { ...cfg };
  for (const f of TEXT_FIELDS) next[f] = $(f).value.trim();
  for (const f of CHECKS) next[f] = $(f).checked;
  next.prompt ||= DEFAULT_PROMPT;

  let origin;
  try {
    origin = apiOrigin(next.baseUrl);
  } catch {
    setStatus('The API base URL is not a valid URL.', 'err');
    return;
  }
  api.permissions
    .request({ origins: [origin] })
    .catch(() => false)
    .then(async (granted) => {
      cfg = next;
      await api.storage.local.set({ cfg });
      setStatus(granted ? 'Saved' : 'Saved, but Firefox was not allowed to reach the API host', granted ? 'ok' : 'err');
    });
});

(async () => {
  cfg = await loadCfg();
  render();
  loadModelList();
})();
