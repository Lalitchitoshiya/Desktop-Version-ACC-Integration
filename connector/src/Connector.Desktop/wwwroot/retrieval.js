'use strict';
const retrievalDialog = document.getElementById('retrieval-dialog');
const retrievalQueue = [];
const retrievalSeen = new Set();
let activeRetrieval = null;
let retrievalOperation = null;
let retrievalAction = null;
let retrievalContextBinding = null;
let retrievalPending = false;
let retrievalFolderTrail = [];
let retrievalFolder = null;
let retrievalBlocked = false;
let retrievalFinished = false;
let retrievalSelected = false;
let retrievalDownloaded = false;
let retrievalImportJob = null;
let retrievalImportExpiry = 0;
const r = id => document.getElementById(id);
function retrievalControls() {
  if(retrievalImportJob && Date.now() >= retrievalImportExpiry) {
    retrievalImportJob=null; r('r-import-result').textContent='Opening checks expired. Click Open in WS Pro to check again.';
  }
  const busy = cloudBusy || retrievalPending;
  r('r-connect').textContent = cloudConnected ? 'Reconnect Autodesk' : 'Connect Autodesk';
  retrievalDialog.querySelectorAll('[data-retrieval]').forEach(x => x.disabled = busy);
  ['r-units','r-crs','r-evidence','r-remember-context'].forEach(id=>r(id).disabled=busy);
  r('r-hubs').disabled = busy || !cloudConnected;
  ['r-hub','r-project','r-root','r-item','r-version'].forEach(id => {
    r(id).disabled = busy || !cloudConnected || r(id).options.length < 2 || retrievalBlocked;
  });
  r('r-open').disabled = busy || !cloudConnected || !r('r-version').value || retrievalBlocked || retrievalFinished;
  r('r-recheck-context').disabled = busy || retrievalFinished || !cloudConnected || !r('r-version').value;
  r('r-back').disabled = busy || retrievalFolderTrail.length < 2;
  r('r-cancel').disabled = !cloudBusy;
  r('close-retrieval').disabled = busy;
}
function resetRetrieval() {
  retrievalContextBinding=null; r('r-recheck-context').hidden=true; r('r-context-status').textContent='';
  retrievalFinished=false; r('r-open-message').textContent='';
  r('r-context').open=false; r('r-context').hidden=true; r('r-technical').open=false; r('r-technical').hidden=true;
  retrievalImportJob=null; retrievalImportExpiry=0; r('r-evidence').checked=false; r('r-units').value=''; r('r-crs').value=''; r('r-import-result').textContent='';
  r('r-preflight-result').replaceChildren();
  retrievalDownloaded=false; r('r-target-result').textContent='';
  retrievalSelected=false; r('r-download-result').textContent='';
  for (const [id,label] of [['r-hub','Select account'],['r-project','Select project'],['r-root','Select top folder'],
    ['r-item','Select publication'],['r-version','Select exact record version']]) emptySelect(id,label);
  r('r-children').replaceChildren(); r('r-selected').textContent = ''; r('r-warning').textContent = '';
  r('r-path').textContent = ''; retrievalFolderTrail = []; retrievalFolder = null; retrievalBlocked = false;
}
function rCommand(action, fields = {}) {
  if (!activeRetrieval || cloudBusy || retrievalPending) return;
  retrievalAction = action;
  retrievalOperation = String(Date.now()) + '-' + Math.random().toString(16).slice(2);
  retrievalPending = true; retrievalBlocked = false; r('r-open-message').textContent='';
  const importing=['prepare-import','import','open'].includes(action);
  if(!importing) {retrievalContextBinding=null; r('r-evidence').checked=false; r('r-context').hidden=true; r('r-context-status').textContent='';r('r-recheck-context').hidden=true;}
  if(!importing) { retrievalImportJob=null; r('r-import-result').textContent=''; }
  if(!importing && action !== 'download' && action !== 'check-target' && action !== 'preflight') retrievalSelected=false;
  if(!importing && action !== 'check-target' && action !== 'preflight') retrievalDownloaded=false;
  if(action !== 'preflight') r('r-target-result').textContent='';
  if(action !== 'check-target') r('r-preflight-result').replaceChildren();
  if(!importing && action !== 'preflight' && action !== 'check-target') {
    r('r-download-result').textContent='';
    r('r-selected').textContent='';
  }
  r('r-warning').textContent = '';
  r('retrieval-status').textContent = action === 'open' ? 'Opening model: downloading and checking source...' : 'Loading ACC information...';
  retrievalControls();
  cloudCommand('retrieval-' + action, { requestId: activeRetrieval.intent.requestId, operationId: retrievalOperation, ...fields });
}
function showNextRetrieval() {
  if (retrievalDialog.open || document.getElementById('upload-dialog').open || !retrievalQueue.length) return;
  activeRetrieval = retrievalQueue.shift(); retrievalOperation = null; retrievalPending = false;
  resetRetrieval();
  r('retrieval-target').textContent = activeRetrieval.intent.networkName;
  r('retrieval-request').textContent = activeRetrieval.intent.requestId;
  r('retrieval-owner').textContent = 'WS Pro process ' + activeRetrieval.intent.processId;
  r('retrieval-status').textContent = 'Choose a publication and version, then Open in WS Pro. Download and checks run automatically; no target changes occur until final confirmation.';
  retrievalDialog.showModal(); r('retrieval-title').focus(); retrievalControls();
}
function cancelRetrieval() {
  if (!activeRetrieval || r('close-retrieval').disabled) return;
  r('close-retrieval').disabled = true;
  window.chrome.webview.postMessage('cancel-retrieval:' + activeRetrieval.intent.requestId);
}
function rOpenFolder(id, name, back = false) {
  if (!back) retrievalFolderTrail.push({id,name});
  retrievalFolder = id; r('r-path').textContent = retrievalFolderTrail.map(x => x.name).join(' / ');
  r('r-children').replaceChildren(); emptySelect('r-item','Select publication'); emptySelect('r-version','Select exact record version');
  rCommand('contents', { folderId: id });
}
r('r-connect').onclick = () => cloudCommand('connect');
r('r-settings').onclick = () => cloudCommand('save-settings', {clientId:r('r-client').value,redirectUri:r('r-callback').value});
r('r-cancel').onclick = () => cloudCommand('cancel');
r('r-hubs').onclick = () => { resetRetrieval(); rCommand('hubs'); };
r('r-hub').onchange = () => {
  emptySelect('r-project','Select project'); emptySelect('r-root','Select top folder'); emptySelect('r-item','Select publication'); emptySelect('r-version','Select exact record version');
  r('r-children').replaceChildren(); retrievalFolderTrail=[]; r('r-path').textContent='';
  r('r-selected').textContent='';
  if(r('r-hub').value) rCommand('projects',{hubId:r('r-hub').value}); else rCommand('clear');
};
r('r-project').onchange = () => {
  emptySelect('r-root','Select top folder'); emptySelect('r-item','Select publication'); emptySelect('r-version','Select exact record version');
  r('r-children').replaceChildren(); retrievalFolderTrail=[]; r('r-path').textContent=''; r('r-selected').textContent='';
  if(r('r-project').value) rCommand('folders',{projectId:r('r-project').value}); else rCommand('clear');
};
r('r-root').onchange = () => {
  retrievalFolderTrail=[]; r('r-selected').textContent=''; emptySelect('r-item','Select publication'); emptySelect('r-version','Select exact record version'); r('r-children').replaceChildren();
  if(r('r-root').value) rOpenFolder(r('r-root').value,r('r-root').selectedOptions[0].textContent); else rCommand('clear');
};
r('r-item').onchange = () => {
  emptySelect('r-version','Select exact record version'); r('r-selected').textContent='';
  if(r('r-item').value) rCommand('versions',{itemId:r('r-item').value}); else rCommand('clear');
};
r('r-version').onchange = () => { r('r-selected').textContent=''; rCommand('clear'); };
['r-units','r-crs','r-evidence'].forEach(id=>r(id).addEventListener('input',()=>{retrievalImportJob=null;r('r-import-result').textContent='Context updated. Click Open in WS Pro to continue.';retrievalControls();}));
r('r-open').onclick=()=>rCommand('open',{versionId:r('r-version').value,unitsEvidence:r('r-units').value,crsEvidence:r('r-crs').value,confirmedEvidence:r('r-evidence').checked,contextBinding:retrievalContextBinding,rememberContext:r('r-remember-context').checked});
r('r-recheck-context').onclick=()=>{r('r-evidence').checked=false;rCommand('open',{versionId:r('r-version').value,forgetContext:true});};
setInterval(retrievalControls,1000);
r('r-back').onclick = () => {
  if(retrievalFolderTrail.length<2) return;
  retrievalFolderTrail.pop(); const parent=retrievalFolderTrail[retrievalFolderTrail.length-1];
  rOpenFolder(parent.id,parent.name,true);
};
r('close-retrieval').onclick = cancelRetrieval;
retrievalDialog.addEventListener('cancel', event => { event.preventDefault(); cancelRetrieval(); });
document.getElementById('upload-dialog').addEventListener('close', showNextRetrieval);
window.addEventListener('upload-state', retrievalControls);
window.chrome.webview.addEventListener('message', event => {
  const data = event.data;
  if(data.type==='autodesk-status') {
    r('r-client').value=data.settings.clientId; r('r-callback').value=data.settings.redirectUri;
    r('r-account').textContent=data.account.connected ? 'Signed-in user: '+data.account.displayName : 'Not connected';
    if(retrievalDialog.open) {
      r('retrieval-status').textContent=data.message;
      if(retrievalPending && retrievalAction==='open') r('r-open-message').textContent=data.message;
    }
  }
  if(data.type==='autodesk-clear') { resetRetrieval(); retrievalOperation=null; }
  if(data.type==='autodesk-idle') {
    retrievalPending=false;
    r('r-account').textContent=data.account.connected ? 'Signed-in user: '+data.account.displayName : 'Not connected';
    if(!data.account.connected) resetRetrieval();
    retrievalControls();
  }
  if (data.type === 'retrieval-request' && !retrievalSeen.has(data.receipt.intent.requestId)) {
    retrievalSeen.add(data.receipt.intent.requestId); retrievalQueue.push(data.receipt); showNextRetrieval();
  }
  if (data.requestId !== activeRetrieval?.intent.requestId) return;
  if(data.operationId && data.operationId!==retrievalOperation) return;
  if(data.type==='retrieval-list') {
    const entries=data.listing.entries; retrievalBlocked=data.kind!=='hubs' && data.listing.warnings.length>0;
    r('r-warning').textContent=data.listing.warnings.join(' ');
    if(data.kind==='hubs') options('r-hub',entries,'Select account');
    if(data.kind==='projects') options('r-project',entries,'Select project');
    if(data.kind==='folders') options('r-root',entries,'Select top folder');
    if(data.kind==='versions') options('r-version',entries.map(x=>({...x,name:
      'Record version '+(x.versionNumber ?? '?')+' — '+(x.createdAt ?? 'date unavailable')+' — '+x.id})), 'Select exact record version');
    if(data.kind==='contents') {
      options('r-item',entries.filter(x=>x.type==='items'), 'Select publication');
      r('r-children').replaceChildren();
      for(const entry of entries.filter(x=>x.type==='folders')) {
        const button=document.createElement('button'); button.className='btn'; button.textContent='Open '+entry.name;
        button.setAttribute('data-retrieval',''); button.onclick=()=>rOpenFolder(entry.id,entry.name); r('r-children').append(button);
      }
    }
    r('retrieval-status').textContent=entries.length ? 'Listing loaded. Select the next entry.' : 'No matching accessible entries. Choose another folder or refresh.';
  }
  if(data.type==='retrieval-context-needed') {
    if(retrievalContextBinding!==data.contextBinding) r('r-evidence').checked=false;
    retrievalContextBinding=data.contextBinding; r('r-context').hidden=false; r('r-context').open=true;
    r('r-context-evidence').hidden=data.simple===true;
    r('r-context-description').textContent='Confirm that '+(data.modelName||'this source')+' and target '+(data.targetName||'network')+' use matching units, coordinate grid and elevation reference. Values are copied unchanged; no projection is assigned.';
    r('r-recheck-context').hidden=false; r('r-context').scrollIntoView({block:'center'}); r('r-evidence').focus();
  }
  if(data.type==='retrieval-context-ready') {r('r-context').hidden=true;r('r-context-status').textContent=data.message;r('r-recheck-context').hidden=false;}
  if(data.type==='retrieval-preflight') {
    const blockers=data.plan.blockers.filter(x=>x.code!=='units_crs_unverified');
    const box=r('r-preflight-result'); box.replaceChildren();
    r('r-technical').hidden=blockers.length===0;
    r('r-technical').open=blockers.length>0;
    for(const issue of blockers) {
      const p=document.createElement('p');
      p.textContent=[issue.table,issue.field].filter(Boolean).join('.')+': '+issue.message;
      box.append(p);
    }
    if(blockers.length) r('r-open-message').textContent=r('r-import-result').textContent='Cannot open this model: '+blockers[0].message;

  }
  if(data.type==='retrieval-import-state') {
    retrievalFinished=['Committed','RolledBack','FailedBeforeWrite','OutcomeUnknown','Cancelled','Blocked'].includes(data.state);
    retrievalImportJob=data.state==='Ready'?data.jobId:null;
    retrievalImportExpiry=Date.parse(data.expiresAt);
    if(['Committed','RolledBack','FailedBeforeWrite','OutcomeUnknown','Claimed'].includes(data.state)) { retrievalDownloaded=false; retrievalSelected=false; }
    if(data.state==='Blocked') {r('r-technical').hidden=false; r('r-technical').open=true;}
    r('r-import-result').textContent='Import state: '+data.state+'. '+(data.blockers||[]).join(' ')+' '+(data.result?.message||'')+(data.result?.state==='Committed'?' Verified and committed rows: '+data.result.rows+'. Save and inspect the network in WS Pro.':'');
    r('r-open-message').textContent=r('r-import-result').textContent;
    retrievalControls();
  }
  if(data.type==='retrieval-target-reviewed') {
    r('r-target-result').textContent='Target acknowledged: database '+data.identity.databaseGuid+', network '+data.identity.networkType+' / '+data.identity.networkId+'. '+data.tableCount+' tables checked empty. Target identity and empty-network checks are repeated automatically before import.';
  }
  if(data.type==='retrieval-downloaded') {
    retrievalDownloaded=true;
    const d=data.result;
    r('r-download-result').textContent='Downloaded and checksum verified: '+d.modelName+' / '+d.bytes+' bytes. Source version: '+d.sourceVersionId+'. SHA-256: '+d.sha256+'. Source verified. Target and compatibility checks run automatically before import.';
  }
  if(data.type==='retrieval-selected') {
    retrievalSelected=true;
    const s=data.selection;
    r('r-selected').textContent='Selected: '+s.itemName+' / record version '+(s.versionNumber ?? '?')+
      '. Exact version ID: '+s.versionId+'. Approval: not verified. Source package validation and download are next.';
    r('retrieval-status').textContent='Publication-record selection saved. No source has been downloaded and nothing was imported.';
  }
  if (data.type === 'retrieval-cancelled') {
    retrievalDialog.close(); activeRetrieval=null; showNextRetrieval(); window.dispatchEvent(new Event('retrieval-closed'));
  }
  if (data.type === 'retrieval-error') {
    r('r-open-message').textContent=data.message; r('r-open-message').scrollIntoView({block:'center'});
    r('retrieval-status').textContent=data.message; r('close-retrieval').disabled=false;
  }
});
