'use strict';
let preparationRequest = null;
let preparationBusy = false;
const prep = id => document.getElementById(id);
function selectPreparation(requestId) {
  preparationRequest = requestId;
  prep('preparation-result').replaceChildren();
  prep('preparation-status').textContent = '';
  prep('prepare-package').disabled = preparationBusy;
  window.chrome.webview.postMessage('get-preparation:' + requestId);
}
prep('prepare-package').onclick = () => {
  if (preparationRequest) {
    prep('preparation-result').replaceChildren();
    window.chrome.webview.postMessage('prepare-package:' + preparationRequest);
  }
};
prep('cancel-preparation').onclick = () => window.chrome.webview.postMessage('cancel-preparation');
window.chrome.webview.addEventListener('message', event => {
  const data = event.data;
  if (data.type === 'preparation-status') {
    preparationBusy = data.busy;
    prep('prepare-package').disabled = preparationBusy;
    prep('cancel-preparation').disabled = !preparationBusy;
    if (data.requestId === preparationRequest) prep('preparation-status').textContent = data.message;
  }
  if (data.type !== 'preparation-report' || data.requestId !== preparationRequest) return;
  const target = prep('preparation-result'); target.replaceChildren();
  if (!data.report) return;
  const report = data.report;
  const add = value => { const p = document.createElement('p'); p.textContent = value; target.append(p); };
  add(report.state === 'Prepared' ? 'Prepared locally - not uploaded to ACC' : 'Preparation blocked');
  add(report.nodes + ' geometry nodes / ' + report.links + ' geometry links');
  if (report.directory) add('Package: ' + report.directory);
  if (report.sourceSha256) add('Source SHA-256: ' + report.sourceSha256);
  for (const blocker of report.blockers) add('Blocker: ' + blocker);
  for (const warning of report.warnings) add('Review: ' + warning);
});
