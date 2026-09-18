'use strict';
const cloud = id => document.getElementById(id);
let cloudConnected = false;
let cloudBusy = false;
let cloudPreparing = false;
let cloudCanPublish = false;
let cloudDestination = null;
let publicationRequest = null;
let publicationPrepared = false;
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
  cloud('publication-prerequisites').textContent = needed.length ? needed.join(' ') : 'Ready to publish to the selected folder. You will review the destination before upload.';
  window.dispatchEvent(new Event('upload-state'));
}
function emptySelect(id, placeholder) {
  const option = document.createElement('option'); option.value = ''; option.textContent = placeholder;
  cloud(id).replaceChildren(option);
}
function clearContents() {
  cloudDestination = null; cloudControls();
  cloud('cloud-contents').replaceChildren(); cloud('cloud-selection').textContent = '';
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
  publicationRequest = event.detail.requestId; publicationPrepared = false;
  cloud('publication-name').value = event.detail.name.replace(/[^A-Za-z0-9_-]/g, '_').slice(0, 80) || 'WaterNetwork';
  cloudControls();
});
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
    const result = cloud('publication-result'); result.replaceChildren();
    const add = value => { const p = document.createElement('p'); p.textContent = value; result.append(p); };
    add('Publication: ' + data.publication.state + ' / Translation: ' + data.publication.translation);
    add('Model: ' + data.publication.modelName + ' / Folder: ' + data.publication.target.folderId);
    for (const file of data.publication.files) add(file.name + ': ' + (file.versionId ?? 'Not committed'));
  }
  if (data.type === 'autodesk-clear') clearCloud();
  if (data.type === 'autodesk-status') {
    cloudConnected = data.account.connected; cloudCanPublish = data.account.canPublish; cloudBusy = data.busy;
    cloud('account-name').textContent = cloudConnected ? 'Connected: ' + (data.account.displayName ?? 'Autodesk account') : 'No Autodesk account connected';
    cloud('autodesk-message').textContent = data.message;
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
      for (const entry of entries) {
        const row = document.createElement('tr');
        const name = document.createElement('td'); name.textContent = entry.name;
        const type = document.createElement('td'); type.textContent = entry.type;
        const action = document.createElement('td');
        if (entry.type === 'folders') {
          const button = document.createElement('button'); button.textContent = 'Open folder'; button.className = 'btn';
          button.setAttribute('data-working', ''); button.onclick = () => browseFolder(entry.id, entry.name); action.append(button);
        } else {
          action.textContent = 'Read-only';
        }
        row.append(name, type, action); cloud('cloud-contents').append(row);
      }
      if (entries.length === 0) {
        const row = document.createElement('tr'); const cell = document.createElement('td');
        cell.colSpan = 3; cell.textContent = 'No accessible contents returned.'; row.append(cell); cloud('cloud-contents').append(row);
      }
      cloudControls();
    }
  }
});
clearCloud(); cloudControls();
