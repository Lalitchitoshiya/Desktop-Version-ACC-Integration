'use strict';
const receipts = new Map();
let selectedReceipt = null;
const el = id => document.getElementById(id);
const text = (id, value) => { el(id).textContent = value; };
function show(receipt) {
  selectedReceipt = receipt;
  window.dispatchEvent(new CustomEvent('inspection-selected', { detail: { requestId: receipt.intent.requestId, name: receipt.intent.networkName } }));
  selectPreparation(receipt.intent.requestId);
  el('summary').hidden = false;
  text('network', receipt.intent.networkName);
  text('nodes', (receipt.metadata?.network.nodes.total ?? 0) + ' recognized nodes');
  text('links', (receipt.metadata?.network.links.total ?? 0) + ' recognized links');
  text('size', (receipt.sizeBytes / 1024).toFixed(1) + ' KiB');
  text('state', receipt.state === 'Inspected' ? 'Inspected locally — not uploaded to ACC' : 'Needs attention — not uploaded to ACC');
  text('source', receipt.intent.fileName + ' · ' + receipt.intent.sourceToolVersion);
  text('request', receipt.intent.requestId); text('hash', receipt.sha256);
  el('warnings').replaceChildren();
  const warnings = [...(receipt.metadata?.parseWarnings ?? [])];
  if (receipt.parseError) warnings.unshift(receipt.parseError);
  if (receipt.intent.fileName.toLowerCase().endsWith('.csv'))
    warnings.push('Sectioned WS Pro CSV normalizes commas/newlines; complex fields are not guaranteed to round-trip.');
  for (const warning of warnings) {
    const li = document.createElement('li'); li.textContent = warning; el('warnings').append(li);
  }
}
function receive(receipt) {
  receipts.set(receipt.intent.requestId, receipt);
  const recent = [...receipts.values()].sort((a,b) => b.receivedAt.localeCompare(a.receivedAt)).slice(0,20);
  receipts.clear(); recent.forEach(item => receipts.set(item.intent.requestId, item));
  el('empty').hidden = true; el('history').replaceChildren();
  for (const item of recent) {
    const row = document.createElement('tr');
    for (const value of [item.intent.networkName, new Date(item.receivedAt).toLocaleString(), item.state]) {
      const cell = document.createElement('td'); cell.textContent = value; row.append(cell);
    }
    const cell = document.createElement('td'); const button = document.createElement('button');
    button.className = 'btn'; button.textContent = 'Inspect'; button.onclick = () => show(item);
    cell.append(button); row.append(cell); el('history').append(row);
  }
  if (!document.getElementById('upload-dialog').open) show(receipt); text('status', 'Export received and saved locally. No cloud operation was performed.');
}
el('choose').onclick = () => window.chrome.webview.postMessage('choose-export');
window.chrome.webview.addEventListener('message', event => {
  if (event.data.type === 'receipt') receive(event.data.receipt);
  if (event.data.type === 'status') text('status', event.data.message);
});
window.chrome.webview.postMessage('ready');
