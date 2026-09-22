'use strict';
const retrievalDialog = document.getElementById('retrieval-dialog');
const retrievalQueue = [];
const retrievalSeen = new Set();
let activeRetrieval = null;
function showNextRetrieval() {
  if (retrievalDialog.open || document.getElementById('upload-dialog').open || !retrievalQueue.length) return;
  activeRetrieval = retrievalQueue.shift();
  document.getElementById('retrieval-target').textContent = activeRetrieval.intent.networkName;
  document.getElementById('retrieval-request').textContent = activeRetrieval.intent.requestId;
  document.getElementById('retrieval-owner').textContent = 'WS Pro process ' + activeRetrieval.intent.processId;
  document.getElementById('retrieval-status').textContent =
    'Desktop handoff received. ACC model selection, download and import are not available in this step. Target identity and emptiness have not been verified for import. Nothing has been downloaded or changed in WS Pro.';
  document.getElementById('close-retrieval').disabled = false;
  retrievalDialog.showModal();
  document.getElementById('retrieval-title').focus();
}
function cancelRetrieval() {
  if (!activeRetrieval || document.getElementById('close-retrieval').disabled) return;
  document.getElementById('close-retrieval').disabled = true;
  window.chrome.webview.postMessage('cancel-retrieval:' + activeRetrieval.intent.requestId);
}
document.getElementById('close-retrieval').onclick = cancelRetrieval;
retrievalDialog.addEventListener('cancel', event => { event.preventDefault(); cancelRetrieval(); });
document.getElementById('upload-dialog').addEventListener('close', showNextRetrieval);
window.chrome.webview.addEventListener('message', event => {
  const data = event.data;
  if (data.type === 'retrieval-request' && !retrievalSeen.has(data.receipt.intent.requestId)) {
    retrievalSeen.add(data.receipt.intent.requestId);
    retrievalQueue.push(data.receipt);
    showNextRetrieval();
  }
  if (data.requestId === activeRetrieval?.intent.requestId && data.type === 'retrieval-cancelled') {
    retrievalDialog.close();
    activeRetrieval = null;
    showNextRetrieval();
    window.dispatchEvent(new Event('retrieval-closed'));
  }
  if (data.requestId === activeRetrieval?.intent.requestId && data.type === 'retrieval-error') {
    document.getElementById('retrieval-status').textContent = data.message;
    document.getElementById('close-retrieval').disabled = false;
  }
});
