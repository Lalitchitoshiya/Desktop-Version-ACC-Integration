'use strict';
const receipts = new Map();
let selectedReceipt = null;
const el = id => document.getElementById(id);
const text = (id, value) => { el(id).textContent = value; };
// Selects a received export for preparation/upload. The model card is shown only when
// the user clicks Inspect in Recent local inspections (reveal = true).
function show(receipt, reveal = false) {
  selectedReceipt = receipt;
  window.dispatchEvent(new CustomEvent('inspection-selected', { detail: { requestId: receipt.intent.requestId, name: receipt.intent.networkName } }));
  selectPreparation(receipt.intent.requestId);
  if (reveal) el('summary').hidden = false;
  text('network', receipt.intent.networkName);
  text('nodes', (receipt.metadata?.network.nodes.total ?? 0) + ' recognized nodes');
  text('links', (receipt.metadata?.network.links.total ?? 0) + ' recognized links');
}
el('close-summary').onclick = () => { el('summary').hidden = true; };
function receive(receipt) {
  receipts.set(receipt.intent.requestId, receipt);
  const recent = [...receipts.values()].sort((a,b) => b.receivedAt.localeCompare(a.receivedAt)).slice(0,20);
  receipts.clear(); recent.forEach(item => receipts.set(item.intent.requestId, item));
  el('empty').hidden = true; el('history').replaceChildren();
  el('history-count').textContent = '(' + recent.length + ')';
  for (const item of recent) {
    const row = document.createElement('tr');
    for (const value of [item.intent.networkName, new Date(item.receivedAt).toLocaleString(), item.state]) {
      const cell = document.createElement('td'); cell.textContent = value; row.append(cell);
    }
    const cell = document.createElement('td'); const button = document.createElement('button');
    button.className = 'btn'; button.textContent = 'Inspect'; button.onclick = () => { show(item, true); el('summary').scrollIntoView({block: 'start'}); };
    cell.append(button); row.append(cell); el('history').append(row);
  }
  if (!document.getElementById('upload-dialog').open) show(receipt); text('status', 'Export received and saved locally. No cloud operation was performed.');
}
el('choose').onclick = () => window.chrome.webview.postMessage('choose-export');
// Recent inspections stay collapsed by default to keep the main window compact.
function setHistoryOpen(open) {
  el('history-panel').hidden = !open;
  el('history-toggle').setAttribute('aria-expanded', String(open));
  try { localStorage.setItem('history-open', open ? '1' : '0'); } catch (e) {}
}
el('history-toggle').onclick = () => setHistoryOpen(el('history-panel').hidden);
let historyOpen = false;
try { historyOpen = localStorage.getItem('history-open') === '1'; } catch (e) {}
setHistoryOpen(historyOpen);
window.chrome.webview.addEventListener('message', event => {
  if (event.data.type === 'receipt') receive(event.data.receipt);
  if (event.data.type === 'status') text('status', event.data.message);
});
window.chrome.webview.postMessage('ready');
