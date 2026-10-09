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
    // Once a result is shown, the finished message adds nothing; keep progress and errors only.
    if (data.requestId === preparationRequest)
      prep('preparation-status').textContent = !data.busy && prep('preparation-result').childElementCount ? '' : data.message;
  }
  if (data.type !== 'preparation-report' || data.requestId !== preparationRequest) return;
  const target = prep('preparation-result'); target.replaceChildren();
  prep('preparation-controls').classList.remove('needs-retry');
  if (!data.report) return;
  prep('preparation-status').textContent = '';
  const report = data.report;
  const add = value => { const p = document.createElement('p'); p.textContent = value; target.append(p); };
  // Short, modeller-facing summary. Package path, checksums and generic notes stay in the local report file.
  if (report.state === 'Prepared') {
    add('✓ Ready to publish: ' + report.nodes + ' nodes, ' + report.links + ' links.');
    add('Before publishing, check that the model units and coordinates are correct in WS Pro.');
  } else {
    prep('preparation-controls').classList.add('needs-retry');
    add('This model cannot be published yet:');
    const list = document.createElement('ul');
    for (const blocker of report.blockers) { const li = document.createElement('li'); li.textContent = blocker; list.append(li); }
    target.append(list);
    // The section moves between the main window and the popup, so both labels are kept and CSS picks one.
    const hint = document.createElement('p');
    hint.innerHTML = 'Fix these in WS Pro, export again, or click <span class="label-main">Prepare for ACC</span><span class="label-popup">Try again</span>.';
    target.append(hint);
  }
});
