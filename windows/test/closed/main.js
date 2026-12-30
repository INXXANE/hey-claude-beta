// The same kind of app as Claude: closing its window only hides it, and starting it again opens it.
const { app, BrowserWindow } = require('electron');
if (!app.requestSingleInstanceLock()) app.quit();
else app.whenReady().then(() => {
  const window = new BrowserWindow({ width: 900, height: 700, title: 'Stand-in chat' });
  window.on('close', e => { e.preventDefault(); window.hide(); });
  app.on('second-instance', () => { window.show(); window.focus(); });
  window.loadFile('press.html', { hash: 'drawn' });
});
