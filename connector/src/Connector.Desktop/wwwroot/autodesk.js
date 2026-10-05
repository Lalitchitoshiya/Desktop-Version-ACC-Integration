'use strict';
const cloud = id => document.getElementById(id);
let cloudConnected = false;
let cloudBusy = false;
let cloudPreparing = false;
let cloudCanPublish = false;
let cloudDestination = null;
let publicationRequest = null;
let publicationPrepared = false;
// Set once the selected package is published; the Publish button is then replaced by a badge.
let publishedView = false;
let currentFolderName = '';
function cloudCommand(action, fields = {}) {
  window.chrome.webview.postMessage(JSON.stringify({ action, ...fields }));
}
function cloudControls() {
  cloud('connect-autodesk').textContent = cloudConnected ? 'Reconnect Autodesk' : 'Connect Autodesk';
  document.querySelectorAll('#autodesk input, #autodesk select, #autodesk button[data-working]')
    .forEach(control => { control.disabled = cloudBusy; });
  cloud('cancel-autodesk').disabled = !cloudBusy;
  cloud('load-hubs').disabled = cloudBusy || !cloudConnected;
  cloud('disconnect-autodesk').disabled = cloudBusy;
  cloud('enable-publishing').disabled = cloudBusy;
  cloud('publish-package').disabled = cloudBusy || cloudPreparing || !cloudCanPublish || !publicationPrepared || !cloudDestination;
  cloud('publication-name').disabled = cloudBusy;
  cloud('translation-status').disabled = cloudBusy || !cloudConnected;
  const needed = [];
  if (cloudBusy || cloudPreparing) needed.push('Wait for the active operation, or use its Cancel button.');
  if (!publicationPrepared) needed.push('Prepare the model successfully.');
  if (!cloudCanPublish) needed.push('Sign in with publishing permission.');
  if (!cloudDestination) needed.push('Select an ACC account, project and folder; wait for folder contents to load.');
  cloud('publication-prerequisites').textContent = publishedView ? ''
    : needed.length ? needed.join(' ') : 'Ready to publish to the selected folder. You will review the destination before upload.';
  window.dispatchEvent(new Event('upload-state'));
}
// Show the Publish button again when the user picks another model, folder or name.
function resetPublishedView() {
  if (!publishedView) return;
  publishedView = false;
  cloud('publish-package').hidden = false; cloud('publish-done').hidden = true;
  cloud('publish-status').hidden = true; cloud('publish-status').textContent = '';
  cloud('autodesk-message').hidden = false; cloud('publication-result').replaceChildren(); cloud('cloud-selection').hidden = false;
  cloudControls();
}
function showPublished(publication) {
  publishedView = true;
  cloud('publish-package').hidden = true; cloud('publish-done').hidden = false;
  cloud('publish-status').hidden = false; cloud('autodesk-message').hidden = true;
  const version = (publication.files.find(f => f.name.endsWith('.publication.json'))?.versionId ?? '').match(/version=(\d+)/)?.[1];
  const result = cloud('publication-result'); result.replaceChildren();
  const summary = document.createElement('p');
  summary.textContent = publication.modelName + ' saved to ' + (currentFolderName || 'the selected folder') + (version ? ' as version ' + version + '.' : '.');
  result.append(summary);
  cloud('cloud-selection').hidden = true;
  cloudControls();
}
function emptySelect(id, placeholder) {
  const option = document.createElement('option'); option.value = ''; option.textContent = placeholder;
  cloud(id).replaceChildren(option);
}
function clearContents() {
  cloudDestination = null; cloudControls();
  cloud('cloud-contents').replaceChildren(); cloud('cloud-contents-table').hidden = true; cloud('cloud-selection').textContent = '';
}
function clearCloud() {
  emptySelect('cloud-hub', 'Select an ACC account');
  emptySelect('cloud-project', 'Select a project');
  emptySelect('cloud-folder', 'Select a top folder');
  clearContents(); cloud('cloud-warnings').textContent = '';
}
function options(id, entries, placeholder) {
  emptySelect(id, placeholder);
  for (const entry of entries) {
    const option = document.createElement('option'); option.value = entry.id; option.textContent = entry.name;
    cloud(id).append(option);
  }
}
cloud('save-autodesk').onclick = () => cloudCommand('save-settings', {
  clientId: cloud('client-id').value, redirectUri: cloud('redirect-uri').value
});
cloud('connect-autodesk').onclick = () => cloudCommand('connect');
cloud('enable-publishing').onclick = () => cloudCommand('connect-publish');
cloud('translation-status').onclick = () => cloudCommand('translation');
cloud('publish-package').onclick = () => cloudCommand('publish', { requestId: publicationRequest, modelName: cloud('publication-name').value, hubId: cloud('cloud-hub').value, projectId: cloud('cloud-project').value, folderId: cloudDestination });
window.addEventListener('inspection-selected', event => {
  publicationRequest = event.detail.requestId; publicationPrepared = false; resetPublishedView();
  cloud('publication-name').value = event.detail.name.replace(/[^A-Za-z0-9_-]/g, '_').slice(0, 80) || 'WaterNetwork';
  cloudControls();
});
cloud('publication-name').addEventListener('input', resetPublishedView);
cloud('disconnect-autodesk').onclick = () => cloudCommand('disconnect');
cloud('cancel-autodesk').onclick = () => cloudCommand('cancel');
cloud('load-hubs').onclick = () => { clearCloud(); cloudCommand('hubs'); };
cloud('cloud-hub').onchange = () => {
  emptySelect('cloud-project', 'Select a project'); emptySelect('cloud-folder', 'Select a top folder'); clearContents();
  if (cloud('cloud-hub').value) cloudCommand('projects', { hubId: cloud('cloud-hub').value });
};
cloud('cloud-project').onchange = () => {
  emptySelect('cloud-folder', 'Select a top folder'); clearContents();
  if (cloud('cloud-project').value) cloudCommand('folders', { hubId: cloud('cloud-hub').value, projectId: cloud('cloud-project').value });
};
function browseFolder(id, name) {
  resetPublishedView(); currentFolderName = name;
  clearContents(); cloud('cloud-selection').textContent = 'Folder: ' + name;
  cloudCommand('contents', { projectId: cloud('cloud-project').value, folderId: id });
}
cloud('cloud-folder').onchange = () => {
  if (cloud('cloud-folder').value)
    browseFolder(cloud('cloud-folder').value, cloud('cloud-folder').selectedOptions[0].textContent);
};
window.chrome.webview.addEventListener('message', event => {
  const data = event.data;
  if (data.type === 'preparation-status') {
    cloudPreparing = data.busy;
    if (data.busy && data.requestId === publicationRequest) publicationPrepared = false;
    cloudControls();
  }
  if (data.type === 'preparation-report' && data.requestId === publicationRequest) {
    publicationPrepared = data.report?.state === 'Prepared'; cloudControls();
  }
  if (data.type === 'publication-result' && data.publication) {
    if (data.publication.state === 'Published') showPublished(data.publication);
    else {
      // Partial or needs reconciliation: keep the Publish / Resume button available.
      resetPublishedView();
      const result = cloud('publication-result'); result.replaceChildren();
      const p = document.createElement('p'); p.className = 'warning';
      p.textContent = 'Publication ' + data.publication.state.toLowerCase() + '. Click Publish / Resume to this folder to finish it.';
      result.append(p);
    }
  }
  if (data.type === 'autodesk-clear') clearCloud();
  if (data.type === 'autodesk-status') {
    cloudConnected = data.account.connected; cloudCanPublish = data.account.canPublish; cloudBusy = data.busy;
    cloud('account-name').textContent = cloudConnected ? 'Connected: ' + (data.account.displayName ?? 'Autodesk account') : 'No Autodesk account connected';
    // After publishing, status messages appear under the Published badge instead of at the top.
    if (publishedView) cloud('publish-status').textContent = data.message;
    else cloud('autodesk-message').textContent = data.message;
    cloud('client-id').value = data.settings.clientId; cloud('redirect-uri').value = data.settings.redirectUri;
    cloudControls();
  }
  if (data.type === 'autodesk-idle') {
    cloudConnected = data.account.connected; cloudCanPublish = data.account.canPublish; cloudBusy = false;
    cloud('account-name').textContent = cloudConnected ? 'Connected: ' + (data.account.displayName ?? 'Autodesk account') : 'No Autodesk account connected';
    if (!cloudConnected) clearCloud();
    cloudControls();
  }
  if (data.type === 'autodesk-list') {
    cloud('cloud-warnings').textContent = data.listing.warnings.join(' ');
    const entries = data.listing.entries;
    if (data.kind === 'hubs') options('cloud-hub', entries, entries.length ? 'Select an ACC account' : 'No accessible ACC accounts returned');
    if (data.kind === 'projects') options('cloud-project', entries, entries.length ? 'Select a project' : 'No accessible projects returned');
    if (data.kind === 'folders') options('cloud-folder', entries, entries.length ? 'Select a top folder' : 'No accessible folders returned');
    if (data.kind === 'contents') {
      cloudDestination = data.folderId;
      cloud('cloud-contents').replaceChildren();
      // Files already in the folder are not listed; only subfolders, so the user can go deeper.
      const subfolders = entries.filter(entry => entry.type === 'folders');
      for (const entry of subfolders) {
        const row = document.createElement('tr');
        const name = document.createElement('td'); name.textContent = entry.name;
        const action = document.createElement('td');
        const button = document.createElement('button'); button.textContent = 'Open folder'; button.className = 'btn';
        button.setAttribute('data-working', ''); button.onclick = () => browseFolder(entry.id, entry.name); action.append(button);
        row.append(name, action); cloud('cloud-contents').append(row);
      }
      cloud('cloud-contents-table').hidden = subfolders.length === 0;
      cloudControls();
    }
  }
});
clearCloud(); cloudControls();
