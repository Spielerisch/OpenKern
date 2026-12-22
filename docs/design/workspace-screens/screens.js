'use strict';
const $ = selector => document.querySelector(selector);
const safe = value => String(value ?? '').replace(/[&<>"']/g, char => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[char]));
const shapes = {
  layers:'<path d="m3 8 9-5 9 5-9 5z M3 12l9 5 9-5 M3 16l9 5 9-5"/>',
  folder:'<path d="M3 7V5h6l2 2h10v12H3z"/>',issue:'<circle cx="12" cy="12" r="8"/><circle cx="12" cy="12" r="2"/>',
  archive:'<rect x="3" y="4" width="18" height="4" rx="1"/><path d="M5 8v12h14V8m-10 4h6"/>',
  users:'<circle cx="9" cy="8" r="3.5"/><path d="M2 20a7 7 0 0 1 14 0M16 5a3.5 3.5 0 0 1 0 7m2 3a5 5 0 0 1 4 5"/>',
  sliders:'<path d="M4 7h8m4 0h4M4 17h3m4 0h9"/><circle cx="14" cy="7" r="2"/><circle cx="9" cy="17" r="2"/>',
  edit:'<path d="m4 16 11-11 4 4L8 20H4zm9-9 4 4"/>',more:'<circle cx="5" cy="12" r="1"/><circle cx="12" cy="12" r="1"/><circle cx="19" cy="12" r="1"/>',
  history:'<path d="M4 10a8 8 0 1 1 1 8m-1-8V5m0 5h5m3-4v6l4 2"/>',arrow:'<path d="M4 12h16m-6-6 6 6-6 6"/>',
  plus:'<path d="M12 5v14M5 12h14"/>',close:'<path d="m6 6 12 12M18 6 6 18"/>',
  fields:'<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M3 10h18m-12 0v10"/>',
  board:'<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M9 4v16m6-16v16"/>',filter:'<path d="M3 6h18M6 12h12m-9 6h6"/>',
  s0:'<circle cx="12" cy="12" r="8" stroke-dasharray="3 2"/>',s1:'<circle cx="12" cy="12" r="8"/><path d="M12 4a8 8 0 0 1 0 16z" fill="currentColor"/>',s2:'<circle cx="12" cy="12" r="8"/><circle cx="12" cy="12" r="3" fill="currentColor"/>',s3:'<circle cx="12" cy="12" r="8"/><path d="m8 12 3 3 5-6"/>'
};
const icon = name => `<svg viewBox="0 0 24 24" aria-hidden="true">${shapes[name] ?? ''}</svg>`;
document.querySelectorAll('[data-icon]').forEach(node=>node.innerHTML=icon(node.dataset.icon));
const states = ['To Do','In Progress','In Review','Done'];
const people = ['Maya','Lukas','Iris','Noah'];
const projects = [
  {id:1,title:'Billing',archived:false},{id:2,title:'Customer portal',archived:false},
  {id:3,title:'Operations',archived:false},{id:4,title:'Legacy invoicing',archived:true}
];
const issues = [
  [42,'Fix invoice rounding',1,'Lukas',1],[38,'Add invoice reference to receipts',1,'Maya',0],
  [44,'Preserve draft line items',1,'Iris',1],[45,'Clarify payment terms',1,'Lukas',2],
  [46,'Align warehouse labels',3,'Lukas',0],[39,'Check returns handoff',3,'Noah',2],
  [47,'Restore account preferences',2,'Maya',1],[50,'Update customer contact form',2,'Noah',0],
  [36,'Update receipt footer',1,'Iris',3],[37,'Validate return address',3,'Maya',3],
  [31,'Replace legacy tax codes',1,'Noah',3,true],[30,'Retire old contact form',2,'Maya',3,true]
].map(([id,title,project,owner,state,archived=false])=>({id,title,project,owner,state,archived,resolution:state===3?'Completed and verified.':'',history:[]}));
const projectBy = id => projects.find(p=>p.id === Number(id));
const issueBy = id => issues.find(r=>r.id === Number(id));
function values(r) { return {Title:r.title, State:states[r.state], Project:projectBy(r.project).title, Assignee:r.owner, Resolution:r.resolution || 'Not set', Archived:r.archived?'Yes':'No'}; }
function entry(name,who,when,data,delta) {return {name,who,when,data:{...data},delta};}
for (const r of issues) {
  const data = values(r);
  const created = {...data,State:states[0],Assignee:'Not set',Archived:'No',Resolution:'Not set'};
  r.history.push(entry('Issue created','Maya','1 Dec · 09:16',created, [['Title','—',r.title]]));
  const assigned = {...created,Assignee:r.owner};
  r.history.push(entry('Assignee updated','Maya','1 Dec · 10:24',assigned,[['Assignee','Not set',r.owner]]));
  if(r.state) r.history.push(entry('Issue started',r.owner,'2 Dec · 09:42',{...assigned,State:states[1]},[['State',states[0],states[1]]]));
  if(r.state>1) r.history.push(entry(r.state===3?'Close approved':'Review requested',r.owner,'2 Dec · 13:42',{...data,Archived:'No'},[['State',states[1],states[r.state]]]));
  if(r.archived) r.history.push(entry('Issue archived','Maya','2 Dec · 16:08',data,[['Archived','No','Yes']]));
}
function writeRecord(r, updates, action) {
  const prev = values(r);
  Object.assign(r,updates);
  const now=values(r);
  r.history.push(entry(action,'Maya','Just now',now,Object.keys(now).filter(k=>now[k]!==prev[k]).map(k=>[k,prev[k],now[k]])));
}
const badge = state => `<span class="state s${state}">${icon('s'+state)}${states[state]}</span>`;
const person = name => `<span class="person"><span class="avatar ${safe(name.toLowerCase())}">${safe(name[0])}</span>${safe(name)}</span>`;
const btn = (label, action, kind='', glyph='') => `<button type="button" class="btn ${kind}" data-action="${safe(action)}">${glyph?icon(glyph):''}${safe(label)}</button>`;
const link = (label,hash,cls='',glyph='') => `<a href="#${safe(hash)}" class="${cls}">${glyph?icon(glyph):''}${safe(label)}</a>`;
const options = (pairs, selected) => pairs.map(([key,label])=>`<option value="${safe(key)}" ${String(selected)===String(key)?'selected':''}>${safe(label)}</option>`).join('');
const choices = values => values.map(v=>[v,v]);
const facts = rows => `<dl class="facts">${rows.map(([key,value])=>`<div><dt>${safe(key)}</dt><dd>${value}</dd></div>`).join('')}</dl>`;
const heading = (title,controls='',id='',tags='') => `<header class="head"><div>${id?`<div class="id">${id}</div>`:''}<h1 tabindex="-1">${safe(title)}</h1>${tags?`<div class="tags">${tags}</div>`:''}</div><div class="btns">${controls}</div></header>`;
const menu = contents => `<details class="pop"><summary aria-label="Record actions" title="Record actions" class="btn icon-btn">${icon('more')}</summary><div class="menu">${contents}</div></details>`;
const tabs = entries=>`<nav class="tabs" aria-label="Sections">${entries.map(([label,hash,current,glyph])=>`<a href="#${hash}" class="tab" ${current?'aria-current="page"':''}>${glyph?icon(glyph):''}${label}</a>`).join('')}</nav>`;
function table(headers, rows, empty='No matching records.') {
  return `<div class="sheet"><table><thead><tr>${headers.map(h=>`<th scope="col">${h}</th>`).join('')}</tr></thead><tbody>${rows.map(row=>`<tr>${row.map(cell=>`<td>${cell}</td>`).join('')}</tr>`).join('')}</tbody></table>${rows.length?'':`<p class="empty">${empty}</p>`}</div>`;
}
const range = (n,scope='Active records only') => `<footer class="foot"><span>${n?'1–'+n+' of '+n:'0 records'}</span><span>${scope}</span></footer>`;
function delta(changes) {return changes.map(([key,from,to])=>`<div class="delta"><b>${safe(key)}</b><span>${safe(from)}</span>${icon('arrow')}<span>${safe(to)}</span></div>`).join('<br>');}
let route, id, area, title, crumb, topActions, onSubmit, toastTimer;
let archiveFilter='All types', boardView='open', boardLayout='board', assignee='Everyone', descending=false;
function present(title, body, submitLabel, callback, context='') {
  const dialog=$('#dialog');
  if(dialog.open) dialog.close();
  onSubmit=callback;
  $('#dialog-body').innerHTML=`<form id="action-form"><div class="modal-head"><span class="id">${safe(context)}</span><button type="button" class="btn icon-btn" data-action="dismiss" aria-label="Close dialog">${icon('close')}</button></div><h2 id="dialog-title">${safe(title)}</h2>${body}${submitLabel?`<div class="form-foot">${btn('Cancel','dismiss')}<button class="btn primary" type="submit">${safe(submitLabel)}</button></div>`:''}</form>`;
  dialog.showModal();
}
function notice(message) {const box=$('#notice');box.textContent=message;box.hidden=false;clearTimeout(toastTimer);toastTimer=setTimeout(()=>box.hidden=true,3200);}
function go(hash) {if(location.hash==='#'+hash) render();else location.hash=hash;}
function issuePage(r,history) {
  area=r.archived?'archive':'issues';title=r.title;crumb=r.archived?'Archive':'Issues';
  const actions=r.archived?btn('Restore…','restore:'+r.id,'primary','archive'):btn('Edit issue','edit:'+r.id,'primary','edit')+menu(btn('Archive issue…','archive:'+r.id));
  const head=heading(r.title,actions,'ISS-'+r.id,badge(r.state)+'<span class="mono">Revision '+r.history.length+'</span>'+(r.archived?'<span class="chip warn">Archived</span>':''));
  const nav=tabs([['Details','record/'+r.id,!history,'fields'],['History','history/'+r.id,history,'history']]);
  if(history) return head+nav+'<section class="timeline">'+r.history.map((item,k)=>`<article class="panel event"><div class="split"><div><h3>${safe(item.name)}</h3><div class="event-meta">Revision ${k+1} · ${safe(item.who)} · ${safe(item.when)}</div></div>${btn('View snapshot','snapshot:'+r.id+':'+k,'row-action')}</div>${delta(item.delta)}</article>`).reverse().join('')+'</section>';
  const move=({0:['Start',1],1:['Request review',2],2:['Resume',1]})[r.state];
  const workflow=r.archived?'<p class="small-rule">Restore this issue to resume its workflow.</p>':move?`<p class="small-rule">Next state · ${states[move[1]]}</p><div class="choices">${btn(move[0]+'…','transition:'+r.id+':'+move[1])}</div>`:'<p class="small-rule">This issue has reached its final state.</p>';
  return head+nav+`<div class="grid"><section class="panel"><div class="panel-head"><h2>Issue details</h2></div>${facts([['Project',link(projectBy(r.project).title,'project/'+r.project,'text','folder')],['Assignee',person(r.owner)],['Resolution',safe(r.resolution)||'<span class="muted">Not set</span>']])}</section><section class="panel flow"><div class="card-title">${icon('layers')}<h2>Workflow</h2></div>${badge(r.state)}${workflow}</section></div>`;
}
function issueForm(r, parent=1) {
  const label=r?'Edit issue':'New issue';
  const project=r?.project ?? parent;
  const body=`<label class="field">Title<input name="title" value="${safe(r?.title)}" required maxlength="160" autofocus></label><div class="pair"><label class="field">Project<select name="project">${options(projects.filter(p=>!p.archived).map(p=>[p.id,p.title]),project)}</select></label><label class="field">Assignee<select name="owner">${options(choices(people),r?.owner||'Maya')}</select></label></div><label class="field">Resolution<input name="resolution" value="${safe(r?.resolution)}"></label>`;
  present(label,body,r?'Save changes':'Create issue', data=>{
    const updates={title:data.get('title').trim(),owner:data.get('owner'),project:Number(data.get('project')),resolution:data.get('resolution').trim()};
    if(!updates.title) return false;
    if(r) writeRecord(r,updates,'Issue updated');
    else {r={id:Math.max(...issues.map(row=>row.id))+1,state:0,archived:false,history:[],...updates};issues.push(r);r.history.push(entry('Issue created','Maya','Just now',values(r),[['Title','—',r.title]]));}
    go('record/'+r.id);notice(r.history.length>1?'Issue updated':'Issue created');
  },r?'ISS-'+r.id:projectBy(project).title);
}
function projectPage(p) {
  area=p.archived?'archive':'projects';title=p.title;crumb=p.archived?'Archive':'Projects';
  const rows=issues.filter(r=>!r.archived && r.project===p.id);
  return heading(p.title,p.archived?btn('Restore…','restore-project:'+p.id,'primary','archive'):'', 'PRJ-'+p.id, p.archived?'<span class="chip warn">Archived</span>':'')+
    `
    <div class="section-tools"><div class="card-title"><h2>Issues</h2><span class="chip">${rows.length}</span></div>${p.archived?'':btn('New issue','new:'+p.id,'','plus')}</div>`+
    table(['Issue','State','Assignee',''],rows.map(r=>[`<span class="mono">ISS-${r.id}</span>`+link(r.title,'record/'+r.id,'record'),badge(r.state),person(r.owner),btn('Move…','move:'+r.id,'row-action')]))+range(rows.length);
}
function projectList() {
  title='Projects';area='projects';crumb='Documents';
  const rows=projects.filter(p=>!p.archived);
  return heading(title)+table(['Project','Issues'],rows.map(p=>[`<span class="mono">PRJ-${p.id}</span>`+link(p.title,'project/'+p.id,'record'),issues.filter(r=>!r.archived&&r.project===p.id).length]))+range(rows.length);
}
function archivePage() {
  title='Archive';area='archive';crumb='Documents';
  const rows=[...issues.filter(r=>r.archived && archiveFilter!=='Project').map(r=>[`<span class="mono">ISS-${r.id}</span>`+link(r.title,'record/'+r.id,'record'),'Issue',badge(r.state)]),
    ...projects.filter(p=>p.archived && archiveFilter!=='Issue').map(p=>[`<span class="mono">PRJ-${p.id}</span>`+link(p.title,'project/'+p.id,'record'),'Project','—'])];
  return heading(title)+`<div class="section-tools"><label class="control">${icon('filter')}Document type <select id="archive-type">${options(choices(['All types','Issue','Project']),archiveFilter)}</select></label></div>`+table(['Record','Document type','State at archive'],rows)+range(rows.length,'Archived records only');
}
function boardPage() {
  area='issues';title='Issues';crumb='Documents';
  const active = activeViews[boardView];
  const scope = active?.filter || 'All';
  const columns = active?.cols || ['Title','Project','Assignee'];
  const sortBy = active?.by || 'Title';
  const sortValue = r=>sortBy==='Project'?projectBy(r.project).title:sortBy==='Assignee'?r.owner:r.title;
  const summary = [scope==='All'?null:'State is not Done',scope==='Open and assigned to me'?'Assignee is me':null,assignee==='Everyone'?null:assignee].filter(Boolean).join(' · ');
  const rows=issues.filter(r=>!r.archived && (scope==='All'||r.state!==3) &&
    (scope!=='Open and assigned to me'||r.owner==='Maya') && (assignee==='Everyone'||r.owner===assignee))
    .sort((a,b)=>sortValue(a).localeCompare(sortValue(b))*(descending?-1:1)||a.id-b.id);
  const boards=states.map((s,i)=>{const items=rows.filter(r=>r.state===i);return `<section class="lane s${i}"><h3>${icon('s'+i)}${s}<small>${items.length}</small></h3>${items.map(r=>`<button class="card" data-action="quick:${r.id}"><span class="mono">ISS-${r.id}</span><strong>${safe(r.title)}</strong><span class="split">${safe(projectBy(r.project).title)}<span class="avatar ${r.owner.toLowerCase()}" title="${r.owner}">${r.owner[0]}</span></span></button>`).join('')||'<p class="empty">No matching issues</p>'}</section>`;}).join('');
  return heading('Issues',btn('New issue','new:1','primary','plus'))+`<nav class="tabs" aria-label="Issue views">${[['all','All documents'],...Object.entries(activeViews).map(([key,v])=>[key,v.name])].map(([key,label])=>`<button class="tab" data-action="board-view:${key}" ${key===boardView?'aria-current="page"':''}>${safe(label)}</button>`).join('')}</nav><div class="section-tools"><div class="filters">${btn('Filter'+(summary?' · '+summary:''),'filter','','filter')}${btn('Sort · '+sortBy+' '+(descending?'↓':'↑'),'sort')}<details class="pop"><summary class="btn icon-btn" aria-label="View options">${icon('more')}</summary><div class="menu"><a href="../type-view-controls.html">Customize view…</a></div></details></div><div class="segment">${['board','table'].map(l=>`<button data-action="layout:${l}" aria-pressed="${l===boardLayout}">${icon(l==='board'?'board':'fields')}${l==='board'?'Board':'Table'}</button>`).join('')}</div></div>`+
    (boardLayout==='board'?`<div class="board">${boards}</div>`:table(['Issue',...columns.filter(c=>c!=='Title'),'State'],rows.map(r=>[`<span class="mono">ISS-${r.id}</span><button class="text" data-action="quick:${r.id}">${safe(r.title)}</button>`,...columns.filter(c=>c!=='Title').map(c=>c==='Assignee'?person(r.owner):safe(projectBy(r.project).title)),badge(r.state)])))+range(rows.length);
}
let version=4, nextKey=1, fieldType='Issue', selectedField='title', selectedView='open', editingForm=false;
const originalViews={open:{name:'Open issues',filter:'Open',sort:'Ascending',by:'Title',cols:['Title']},mine:{name:'My open issues',filter:'Open and assigned to me',sort:'Ascending',by:'Title',cols:['Title','Assignee']}};
const originalFields={
  Issue:{title:{name:'Title',kind:'Text',required:true},project:{name:'Project',kind:'Reference',required:false},owner:{name:'Assignee',kind:'Text',required:false},resolution:{name:'Resolution',kind:'Text',required:false}},
  Project:{name:{name:'Name',kind:'Text',required:true}}
};
let activeViews=structuredClone(originalViews), draftViews=structuredClone(originalViews);
let activeFields=structuredClone(originalFields), draftFields=structuredClone(originalFields);
draftViews.open.cols.push('Assignee');
const edited = (a,b) => JSON.stringify(a)!==JSON.stringify(b);
function differences() {
  const changeList=[];
  function compare(type, before, after, labels) {
    for(const [key,item] of Object.entries(after)) {
      if(!edited(before[key],item)) continue;
      const diff=[];
      if(!before[key]) diff.push([type,'—',item.name]);
      else for(const [prop,label] of Object.entries(labels)) {
        const format = val=>Array.isArray(val)?val.join(', '):typeof val==='boolean'?(val?'Yes':'No'):val;
        if(edited(item[prop],before[key][prop])) diff.push([label,format(before[key][prop]),format(item[prop])]);
      }
      changeList.push({type,name:item.name,diff});
    }
  }
  compare('Team view',activeViews,draftViews,{name:'Name',filter:'Filter',sort:'Sort direction',by:'Sort field',cols:'Table columns'});
  for(const type of Object.keys(draftFields)) compare(type+' field',activeFields[type],draftFields[type],{name:'Field label',kind:'Type',required:'Required'});
  return changeList;
}
function draftHeader(origin) {
  const count=differences().length;
  return `<span class="status ${count?'draft':''}" id="draft-status">${count?'Draft · '+count+(count===1?' change':' changes'):'Active · v'+version}</span>`+
    (count?link('Review changes','review/'+origin,'btn primary','arrow'):'');
}
function listItem(action,label,sub,selected) {
  return `<button class="item" type="button" data-action="${safe(action)}" ${selected?'aria-current="true"':''}><strong>${safe(label)}</strong><small>${safe(sub)}</small></button>`;
}
const formFoot=(caption)=>`<div class="form-foot">${btn('Cancel','cancel-edits')}<button class="btn primary" type="submit">${caption}</button></div>`;
function teamPage() {
  area='team';title='Team views';crumb='Workspace settings';topActions=draftHeader(area);
  const item=draftViews[selectedView]||{name:'',filter:'Open',sort:'Ascending',by:'Title',cols:['Title']};
  const items=Object.entries(draftViews).map(([key,v])=>listItem('view:'+key,v.name,'Issue',selectedView===key)).join('');
  return heading(title)+`<div class="editor-grid"><section class="listbox"><div class="split"><h2>Views</h2>${btn('Add view','add-view','','plus')}</div>${items}</section>
  <section class="inspector"><div class="panel-head"><div><div class="id">Issue</div><h2>${safe(item.name)||'New team view'}</h2></div>${icon('users')}</div>
  <form id="view-form"><label class="field">View name<input name="name" value="${safe(item.name)}" required maxlength="80"></label>
  <label class="field">Filter<select name="filter">${options([['All','All active issues'],['Open','State is not Done'],['Open and assigned to me','State is not Done and assignee is me']],item.filter)}</select></label>
  <div class="pair"><label class="field">Sort by<select name="by">${options(choices(['Title','Assignee','Project']),item.by)}</select></label><label class="field">Direction<select name="sort">${options(choices(['Ascending','Descending']),item.sort)}</select></label></div>
  <fieldset><legend>Table columns</legend>${['Title','Assignee','Project'].map(c=>`<label class="check"><input type="checkbox" name="col" value="${c}" ${item.cols.includes(c)?'checked':''} ${c==='Title'?'disabled':''}>${c}</label>`).join('')}</fieldset>
  ${formFoot('Save to draft')}</form></section></div>`;
}
function fieldsPage() {
  area='fields';title='Fields';crumb='Configuration';topActions=draftHeader(area);
  const items=draftFields[fieldType], field=items[selectedField]||{name:'',kind:'Text',required:false};
  const picker=`<label class="control">Document type <select id="config-type">${options(choices(Object.keys(draftFields)),fieldType)}</select></label>`;
  return heading(title,picker)+`<div class="editor-grid"><section class="listbox"><div class="split"><h2>${fieldType} fields</h2>${btn('Add field','add-field','','plus')}</div>${Object.entries(items).map(([key,f])=>listItem('field:'+key,f.name,f.kind,selectedField===key)).join('')}</section>
  <section class="inspector"><div class="panel-head"><div><div class="id">${fieldType} field</div><h2>${safe(field.name)||'New field'}</h2></div>${icon('fields')}</div>
  <form id="field-form"><label class="field">Field label<input name="name" required maxlength="80" value="${safe(field.name)}"></label>
  <label class="field">Field type<select name="kind">${options(choices(selectedField?[field.kind]:['Text','Boolean','Quantity','Date']),field.kind)}</select></label><label class="check"><input type="checkbox" name="required" ${field.required?'checked':''}>Required</label>
  ${formFoot('Save to draft')}</form></section></div>`;
}
function reviewPage() {
  area=id==='fields'?'fields':'team';title='Review changes';crumb=area==='team'?'Team views':'Configuration';
  topActions=link('Back to editor',area,'btn');
  const list=differences();
  const publish=list.length?btn('Publish changes','publish','primary'):'';
  return heading(title,publish,'Workspace proposal')+`<div class="review-banner">${list.length?`Publishing applies ${list.length===1?'this change':`these ${list.length} changes`} to <strong>Issue tracker</strong> as version ${version+1}.`:`<strong>Version ${version} is active.</strong> All reviewed changes are published.`}</div>`+
    list.map(group=>`<section class="panel review-group"><div class="panel-head"><div><div class="id">${safe(group.type)}</div><h2>${safe(group.name)}</h2></div></div>${table(['Setting','Active · v'+version,'Proposed · v'+(version+1)],group.diff.map(row=>row.map(safe)))}</section>`).join('');
}
function render() {
  const bits=location.hash.slice(1).split('/');
  route=bits[0]||'record';id=bits[1]||'42';topActions='';editingForm=false;
  let html='';
  if(route==='record'||route==='history') html=issuePage(issueBy(id)||issueBy(42),route==='history');
  else if(route==='project') html=projectPage(projectBy(id)||projects[0]);
  else if(route==='projects') html=projectList();
  else if(route==='issues') html=boardPage();
  else if(route==='archive') html=archivePage();
  else if(route==='fields') html=fieldsPage();
  else if(route==='review') html=reviewPage();
  else html=teamPage();
  $('#screen').innerHTML=html;$('#draft-actions').innerHTML=topActions;
  const parentLink=({Issues:'issues',Projects:'projects',Archive:'archive','Team views':'team',Configuration:'fields'})[crumb];
  $('#crumbs').innerHTML=icon('layers')+'<span>Issue tracker</span><i>/</i>'+(parentLink?link(crumb,parentLink):safe(crumb));
  document.title=title+' · OpenKern';
  document.querySelectorAll('.rail a').forEach(a=>{if(a.dataset.area===area)a.setAttribute('aria-current','page');else a.removeAttribute('aria-current');});
}
function quick(r) {
  const move=({0:['Start',1],1:['Request review',2],2:['Resume',1]})[r.state];
  const wf=move?btn(move[0]+'…','transition:'+r.id+':'+move[1],'row-action'):'';
  present(r.title,`<div class="split">${badge(r.state)}${wf}</div>${facts([['Project',safe(projectBy(r.project).title)],['Assignee',person(r.owner)],['Revision',r.history.length]])}<div class="form-foot">${link('Open document','record/'+r.id,'btn primary','arrow')}</div>`,null,null,'ISS-'+r.id);
}
function dispatch(action) {
  const [key,arg,val]=action.split(':');
  const r=issueBy(arg);
  if(key==='quick') return quick(r);
  if(key==='edit'||key==='new') return issueForm(key==='edit'?r:null,Number(arg));
  if(key==='dismiss') return $('#dialog').close();
  if(key==='snapshot') {
    const event=r.history[Number(val)];
    return present('Revision '+(Number(val)+1),`<p class="muted">${safe(event.name)} · ${safe(event.who)}</p>${facts(Object.entries(event.data).map(([k,v])=>[k,safe(v)]))}`,null,null,'ISS-'+r.id);
  }
  if(key==='transition') {
    const next=Number(val);
    return present(next===2?'Request review?':next===1 && r.state===0?'Start issue?':'Resume issue?',`<div class="delta">${badge(r.state)}${icon('arrow')}${badge(next)}</div>`,next===2?'Request review':r.state===0?'Start issue':'Resume issue',()=>{writeRecord(r,{state:next},'Workflow state changed');render();notice('Issue moved to '+states[next]);},'ISS-'+r.id+' · '+r.title);
  }
  if(key==='archive'||key==='restore') {
    const restore=key==='restore';
    const body=restore?`<label class="field">Destination state<select name="state">${options(states.map((s,i)=>[i,s]),r.state)}</select></label>`:'<p class="muted">The issue will move to the archive with its revision history.</p>';
    return present((restore?'Restore ':'Archive ')+'ISS-'+r.id+'?',body,restore?'Restore issue':'Archive issue',data=>{writeRecord(r,{archived:!restore,state:restore?Number(data.get('state')):r.state},restore?'Issue restored':'Issue archived');go('record/'+r.id);notice(restore?'Issue restored':'Issue archived');},r.title);
  }
  if(key==='restore-project') {
    const p=projectBy(arg);return present('Restore '+p.title+'?','<p class="muted">The project will return to the project collection.</p>','Restore project',()=>{p.archived=false;render();notice('Project restored');},'PRJ-'+p.id);
  }
  if(key==='move') return present('Move issue',`<p class="muted">Current project · ${safe(projectBy(r.project).title)}</p><label class="field">Destination project<select name="project">${options(projects.filter(p=>!p.archived&&p.id!==r.project).map(p=>[p.id,p.title]),null)}</select></label>`,'Move issue',data=>{writeRecord(r,{project:Number(data.get('project'))},'Project changed');render();notice('ISS-'+r.id+' moved to '+projectBy(r.project).title);},'ISS-'+r.id+' · '+r.title);
  if(key==='filter') return present('Filter issues',`<label class="field">Assignee<select name="assignee">${options(choices(['Everyone',...people]),assignee)}</select></label>`,'Apply filter',data=>{assignee=data.get('assignee');render();});
  if(key==='view'||key==='add-view') selectedView=key==='view'?arg:null;
  if(key==='field'||key==='add-field') selectedField=key==='field'?arg:null;
  if(key==='board-view') {boardView=arg;assignee='Everyone';descending=activeViews[arg]?.sort==='Descending';}
  if(key==='layout') boardLayout=arg;
  if(key==='sort') descending=!descending;
  if(key==='publish') {
    activeViews=structuredClone(draftViews);activeFields=structuredClone(draftFields);version++;
    notice('Version '+version+' published in the mockup');
  }
  if(key==='cancel-edits') {
    if(route==='team'&&!selectedView)selectedView=Object.keys(draftViews)[0];
    if(route==='fields'&&!selectedField)selectedField=Object.keys(draftFields[fieldType])[0];
  }
  render();
}
function guard(continueAction) {
  if(!editingForm) return continueAction();
  present('Discard form edits?','<p class="muted">Your latest edits have not been saved to the draft.</p>','Discard edits',()=>{editingForm=false;continueAction();});
}
document.addEventListener('click',e=>{
  const action=e.target.closest('[data-action]')?.dataset.action;
  if(action) {
    document.querySelectorAll('details.pop[open]').forEach(p=>p.open=false);
    if(['field','view','add-field','add-view'].includes(action.split(':')[0])) guard(()=>dispatch(action));else dispatch(action);
    return;
  }
  const linkEl=e.target.closest('a[href^="#"]');
  if(linkEl) {
    if($('#dialog').open) $('#dialog').close();
    if(editingForm){e.preventDefault();guard(()=>go(linkEl.hash.slice(1)));}
    return;
  }
  if(!e.target.closest('details.pop')) document.querySelectorAll('details.pop[open]').forEach(p=>p.open=false);
});
document.addEventListener('submit',e=>{
  e.preventDefault();const form=e.target,data=new FormData(form);
  if(form.id==='action-form'){const result=onSubmit?.(data);if(result!==false)$('#dialog').close();return;}
  const name=String(data.get('name')||'').trim();
  if(!name){form.elements.namedItem('name').value='';form.reportValidity();return;}
  if(form.id==='view-form'){selectedView ||= 'view'+nextKey++;draftViews[selectedView]={name,filter:data.get('filter'),sort:data.get('sort'),by:data.get('by'),cols:['Title',...data.getAll('col')]};}
  if(form.id==='field-form'){selectedField ||= 'field'+nextKey++;draftFields[fieldType][selectedField]={name,kind:data.get('kind'),required:data.has('required')};}
  render();notice('Saved to workspace draft');
});
document.addEventListener('input',e=>{
  if(!e.target.closest('#field-form,#view-form'))return;
  editingForm=true;$('#draft-status').textContent='Unsaved form edits';
});
document.addEventListener('change',e=>{
  if(e.target.id==='archive-type'){archiveFilter=e.target.value;render();}
  if(e.target.id==='config-type'){
    const next=e.target.value;e.target.value=fieldType;
    guard(()=>{fieldType=next;selectedField=Object.keys(draftFields[next])[0];render();});
  }
});
$('.phone-nav').onclick=()=>{const open=$('#navigation').classList.toggle('open');$('.phone-nav').setAttribute('aria-expanded',String(open));};
window.addEventListener('hashchange',()=>{$('#notice').hidden=true;if($('#dialog').open)$('#dialog').close();$('#navigation').classList.remove('open');$('.phone-nav').setAttribute('aria-expanded','false');render();window.scrollTo(0,0);$('#screen h1')?.focus({preventScroll:true});});
render();
