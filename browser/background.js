const api = globalThis.browser ?? globalThis.chrome;

api.menus.removeAll().then(() => {
  api.menus.create({ id: 'qt-log', title: 'Translation log', contexts: ['action'] });
  api.menus.create({ id: 'qt-settings', title: 'Settings', contexts: ['action'] });
});

api.menus.onClicked.addListener((info) => {
  if (info.menuItemId === 'qt-log') api.tabs.create({ url: api.runtime.getURL('log.html') });
  if (info.menuItemId === 'qt-settings') api.runtime.openOptionsPage();
});

api.runtime.onInstalled.addListener((details) => {
  if (details.reason === 'install') api.runtime.openOptionsPage();
});
