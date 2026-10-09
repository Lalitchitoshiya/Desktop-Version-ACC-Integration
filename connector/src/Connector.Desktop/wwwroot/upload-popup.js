'use strict';
const uploadDialog = document.getElementById('upload-dialog');
const uploadQueue = [];
const seenUploads = new Set();
let activeUpload = null;
let preparationBlocker = null;
let automaticPreparationRequested = false;
let accountsRequested = false;

function uploadState() {
  document.getElementById('close-upload').disabled = cloudBusy || cloudPreparing;
  document.getElementById('upload-queue').textContent = uploadQueue.length
    ? uploadQueue.length + ' additional export(s) waiting. Close this popup to continue to the next.' : '';
  if (uploadDialog.open && cloudConnected && !cloudBusy && !accountsRequested) {
    accountsRequested = true;
    cloudCommand('hubs');
  }
}
function openUpload(receipt) {
  if (uploadDialog.open || document.getElementById("retrieval-dialog").open) {
    if (activeUpload?.intent.requestId !== receipt.intent.requestId &&
        !uploadQueue.some(item => item.intent.requestId === receipt.intent.requestId)) uploadQueue.push(receipt);
    uploadState(); return;
  }
  activeUpload = receipt;
  preparationBlocker = null;
  document.getElementById('upload-validation').open = false;
  document.getElementById('upload-preparation-summary').textContent = 'Checking local preparation...';
  automaticPreparationRequested = false;
  accountsRequested = cloud('cloud-hub').options.length > 1;
  show(receipt);
  document.getElementById('upload-model').textContent = receipt.intent.networkName;
  document.getElementById('upload-counts').textContent =
    (receipt.metadata?.network.nodes.total ?? 0) + ' nodes / ' +
    (receipt.metadata?.network.links.total ?? 0) + ' links';
  const warnings = document.getElementById('upload-source-warnings'); warnings.replaceChildren();
  // Units/CRS is covered by the short note in the preparation summary, so it is not repeated here.
  const sourceWarnings = (receipt.metadata?.parseWarnings ?? []).filter(value => !/units\/crs/i.test(value));
  for (const value of [...sourceWarnings, ...(receipt.parseError ? [receipt.parseError] : [])]) {
    const li = document.createElement('li'); li.textContent = value; warnings.append(li);
  }
  document.getElementById('upload-preparation').append(document.getElementById('preparation-controls'));
  document.getElementById('upload-destination').append(document.getElementById('autodesk'));
  cloud('enable-publishing').textContent = 'Sign in to publish';
  uploadDialog.showModal();
  document.getElementById('upload-title').focus();
  uploadState();
}
function closeUpload() {
  if (cloudBusy || cloudPreparing) return;
  uploadDialog.close();
  document.getElementById('preparation-home').after(document.getElementById('preparation-controls'));
  document.getElementById('autodesk-home').after(document.getElementById('autodesk'));
  cloud('enable-publishing').textContent = 'Enable publishing';
  activeUpload = null;
  if (uploadQueue.length) openUpload(uploadQueue.shift());
}
document.getElementById('open-upload').onclick = () => { if (selectedReceipt) openUpload(selectedReceipt); };
document.getElementById('close-upload').onclick = closeUpload;
uploadDialog.addEventListener('cancel', event => { event.preventDefault(); closeUpload(); });
window.addEventListener('upload-state', uploadState);
window.addEventListener('retrieval-closed', () => {
  if (!uploadDialog.open && !document.getElementById('retrieval-dialog').open && uploadQueue.length)
    openUpload(uploadQueue.shift());
});
window.chrome.webview.addEventListener('message', event => {
  const data = event.data;
  if (uploadDialog.open && data.requestId === activeUpload?.intent.requestId) {
    if (data.type === 'preparation-status' && data.busy) {
      preparationBlocker = null;
      document.getElementById('upload-preparation-summary').textContent = data.message;
    }
    if (data.type === 'preparation-status' && !data.busy && !publicationPrepared) {
      document.getElementById('upload-preparation-summary').textContent = preparationBlocker ?? (data.message + ' Open Model check to review or retry.');
      document.getElementById('upload-validation').open = true;
    }
    if (data.type === 'preparation-report' && data.report) {
      preparationBlocker = data.report.state === 'Prepared' ? null
        : 'Preparation blocked: ' + (data.report.blockers?.[0] ?? 'Review the issues below before publishing.');
      document.getElementById('upload-preparation-summary').textContent = data.report.state === 'Prepared'
        ? 'Model checked and ready to publish.'
        : preparationBlocker;
      if (data.report.state !== 'Prepared') document.getElementById('upload-validation').open = true;
    }
  }
  if (data.type === 'upload-request' && !seenUploads.has(data.receipt.intent.requestId)) {
    seenUploads.add(data.receipt.intent.requestId);
    openUpload(data.receipt);
  }
  if (data.type === 'autodesk-clear') { accountsRequested = false; }
  if (data.type === 'preparation-report' && uploadDialog.open &&
      data.requestId === activeUpload?.intent.requestId && !data.report && !automaticPreparationRequested) {
    automaticPreparationRequested = true;
    window.chrome.webview.postMessage('prepare-package:' + data.requestId);
  }
});
