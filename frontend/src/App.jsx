import { useCallback, useEffect, useMemo, useState } from 'react'
import { api } from './api.js'
import { Icon } from './icons.jsx'

const nav = [
  ['pipeline', 'Possible projects', 'inbox'],
  ['new', 'New intake', 'plus'],
  ['approvals', 'Approvals', 'shield'],
  ['policies', 'Automation policies', 'workflow'],
  ['connectors', 'Connectors', 'plug'],
  ['audit', 'Audit trail', 'activity'],
  ['settings', 'Settings', 'settings'],
]

const statusCopy = {
  Received: 'Received', NeedsInformation: 'Needs information', Processing: 'Processing',
  AwaitingApproval: 'Awaiting approval', Paused: 'Paused', Stopped: 'Stopped', Completed: 'Completed', Failed: 'Needs attention',
  Pending: 'Queued', Running: 'Running', Skipped: 'Skipped', Rejected: 'Rejected',
}

export default function App() {
  const [auth, setAuth] = useState(null)
  const [bootstrap, setBootstrap] = useState(null)
  const [view, setView] = useState('pipeline')
  const [selectedId, setSelectedId] = useState(null)
  const [selected, setSelected] = useState(null)
  const [error, setError] = useState('')
  const [toast, setToast] = useState('')
  const [mobileNav, setMobileNav] = useState(false)
  const [busyKey, setBusyKey] = useState('')

  const load = useCallback(async () => {
    if (auth?.authenticated !== true) return
    try {
      const data = await api.bootstrap()
      setBootstrap(data)
      if (selectedId) setSelected(await api.intake(selectedId))
    } catch (reason) {
      if (reason.status === 401) { setAuth(current => ({ ...(current || {}), configured: true, authenticated: false })); setBootstrap(null) }
      else setError(reason.message)
    }
  }, [selectedId, auth?.authenticated])

  useEffect(() => { api.authStatus().then(setAuth).catch(reason => setError(reason.message)) }, [])
  useEffect(() => { if (auth?.authenticated) load() }, [auth?.authenticated, load])
  useEffect(() => {
    if (!bootstrap?.intakes.some(item => item.status === 'Processing') && selected?.status !== 'Processing') return undefined
    const timer = window.setInterval(load, 650)
    return () => window.clearInterval(timer)
  }, [bootstrap?.intakes, selected?.status, load])
  useEffect(() => {
    if (!toast) return undefined
    const timer = window.setTimeout(() => setToast(''), 4000)
    return () => window.clearTimeout(timer)
  }, [toast])

  async function decide(kind, intakeId, itemId) {
    setBusyKey(`${kind}-${itemId}`); setError('')
    try {
      if (kind === 'approve') await api.approve(intakeId, itemId)
      if (kind === 'reject') await api.reject(intakeId, itemId, 'Rejected by administrator')
      if (kind === 'retry') await api.retry(intakeId, itemId)
      setToast(kind === 'approve' ? 'Approved — dependent automation resumed' : kind === 'retry' ? 'Retry queued' : 'Action rejected')
      await load()
    } catch (reason) { setError(reason.message) }
    finally { setBusyKey('') }
  }

  async function control(kind, intakeId) {
    setBusyKey(`${kind}-${intakeId}`); setError('')
    try {
      if (kind === 'pause') await api.pause(intakeId)
      if (kind === 'resume') await api.resume(intakeId)
      if (kind === 'stop') await api.stop(intakeId)
      setToast(kind === 'pause' ? 'Possible project paused' : kind === 'resume' ? 'Possible project continued' : 'Remaining workflow stopped')
      await load()
    } catch (reason) { setError(reason.message) }
    finally { setBusyKey('') }
  }

  function openIntake(intake) {
    setSelectedId(intake.id); setSelected(intake); setView('detail'); setMobileNav(false)
  }

  if (!auth) return <Loading error={error}/>
  if (!auth.authenticated) return <AuthScreen configured={auth.configured} onAuthenticated={(result) => { setAuth(result); setError('') }}/>
  if (!bootstrap) return <Loading error={error} retry={load}/>
  const title = view === 'detail' ? selected?.intakeNumber || 'Project intake' : nav.find(item => item[0] === view)?.[1]
  const approvals = bootstrap.intakes.flatMap(intake => intake.workflow.filter(item => item.status === 'AwaitingApproval').map(item => ({ intake, item })))

  return <div className="app-shell">
    <Sidebar view={view} setView={(next) => { setView(next); setMobileNav(false) }} organization={bootstrap.settings.organizationName} open={mobileNav} approvals={approvals.length}/>
    <main className="main-shell">
      <header className="topbar">
        <div className="topbar-title">
          <button className="mobile-menu" onClick={() => setMobileNav(!mobileNav)} aria-label="Toggle navigation"><span/><span/><span/></button>
          <div><span className="eyebrow">NoonArch Office Hub · AI operations</span><h1>{title}</h1></div>
        </div>
        <div className="topbar-actions"><div className={`mode-pill ${bootstrap.settings.demoMode ? 'demo' : 'live'}`}><i/>{bootstrap.settings.demoMode ? 'Judge-safe adapters' : 'Connected systems'}</div><button className="logout-button" onClick={async()=>{await api.logout();setBootstrap(null);setAuth({configured:true,authenticated:false})}}>Sign out</button><div className="avatar">AD</div></div>
      </header>
      {error && <div className="error-banner"><Icon name="x" size={16}/><span>{error}</span><button onClick={() => setError('')}>Dismiss</button></div>}
      <div className="page-content">
        {view === 'pipeline' && <Pipeline data={bootstrap} openIntake={openIntake} goNew={() => setView('new')}/>}
        {view === 'new' && <NewIntake demo={bootstrap.demoIntake} onCreated={(intake) => { setToast(`${intake.intakeNumber} received — automation started`); openIntake(intake); load() }}/>}
        {view === 'approvals' && <Approvals approvals={approvals} decide={decide} busyKey={busyKey} openIntake={openIntake}/>}
        {view === 'policies' && <Policies initial={bootstrap.settings.actionPolicies} saved={async () => { setToast('Policies saved for future intakes'); await load() }}/>}
        {view === 'connectors' && <Connectors initial={bootstrap.connectors} notify={setToast} changed={load}/>}
        {view === 'audit' && <Audit/>}
        {view === 'settings' && <Settings initial={bootstrap.settings} saved={async () => { setToast('Settings saved'); await load() }}/>}
        {view === 'detail' && selected && <IntakeDetail intake={selected} decide={decide} control={control} busyKey={busyKey} back={() => setView('pipeline')}/>} 
      </div>
    </main>
    {toast && <div className="toast"><span><Icon name="check" size={15}/></span>{toast}</div>}
  </div>
}

function Sidebar({ view, setView, organization, open, approvals }) {
  return <aside className={`sidebar ${open ? 'open' : ''}`}>
    <div className="brand"><div className="brand-mark"><i/><i/><i/></div><div><strong>NoonArch Office Hub</strong><small>PROJECT INTAKE OS</small></div></div>
    <nav><span className="nav-label">OPERATIONS</span>{nav.slice(0, 3).map(item => <Nav item={item} view={view} setView={setView} key={item[0]} badge={item[0] === 'approvals' ? approvals : 0}/>)}</nav>
    <nav><span className="nav-label">ADMINISTRATION</span>{nav.slice(3).map(item => <Nav item={item} view={view} setView={setView} key={item[0]}/>)}</nav>
    <div className="sidebar-foot"><div className="automation-card"><div className="auto-orb"><Icon name="bolt" size={17}/></div><div><strong>Immediate orchestration</strong><span>Independent branches never wait</span></div></div><div className="org-row"><div className="org-avatar">{initials(organization)}</div><div><strong>{organization}</strong><span>Administrator</span></div></div></div>
  </aside>
}

function Nav({ item: [id, label, icon], view, setView, badge }) {
  const active = view === id || (id === 'pipeline' && view === 'detail')
  return <button className={active ? 'active' : ''} onClick={() => setView(id)}><Icon name={icon} size={18}/><span>{label}</span>{badge > 0 && <b>{badge}</b>}</button>
}

function Pipeline({ data, openIntake, goNew }) {
  const [filter, setFilter] = useState('All')
  const filters = ['All', 'Processing', 'AwaitingApproval', 'Paused', 'Stopped', 'NeedsInformation', 'Completed', 'Failed']
  const visible = filter === 'All' ? data.intakes : data.intakes.filter(item => item.status === filter)
  return <>
    <section className="pipeline-hero">
      <div><span className="section-kicker"><i/>AUTOMATION IS LIVE</span><h2>From possibility to project,<br/><em>without the handoffs.</em></h2><p>Every intake enters one governed pipeline. Automatic branches start immediately; people appear only where policy asks for them.</p><button className="hero-button" onClick={goNew}><Icon name="plus" size={18}/>Create an intake</button></div>
      <div className="flow-visual" aria-hidden="true"><div className="flow-core"><Icon name="spark" size={24}/><span>INTAKE</span></div>{[['contract','Contract'],['erp','Price'],['tasks','ClickUp'],['cad','CAD'],['mail','Email']].map((node,index) => <div className={`flow-node n${index+1}`} key={node[1]}><Icon name={node[0]} size={16}/><span>{node[1]}</span></div>)}</div>
    </section>
    <section className="metric-grid">
      <Metric label="Possible projects" value={data.metrics.possibleProjects} icon="inbox" tone="violet" detail="All intake sources"/>
      <Metric label="Processing now" value={data.metrics.processing} icon="activity" tone="blue" detail="Immediate execution"/>
      <Metric label="Need approval" value={data.metrics.approvals} icon="shield" tone="orange" detail="Policy checkpoints"/>
      <Metric label="Auto actions" value={data.metrics.automaticActions} icon="bolt" tone="lime" detail="Of 10 workflow actions"/>
    </section>
    <section className="panel intake-panel">
      <div className="panel-head"><div><span>OPERATIONS INBOX</span><h3>Possible projects</h3></div><div className="filter-row">{filters.map(item => <button className={filter === item ? 'active' : ''} onClick={() => setFilter(item)} key={item}>{friendlyStatus(item)}</button>)}</div></div>
      {visible.length ? <div className="intake-table">
        <div className="table-head"><span>Intake</span><span>Client / project</span><span>Source</span><span>Progress</span><span>Status</span><span/></div>
        {visible.map(intake => <IntakeRow intake={intake} open={() => openIntake(intake)} key={intake.id}/>)}</div> : <Empty title="No intakes in this view" body="Create an intake or change the filter to see other possible projects." action={goNew}/>}
    </section>
    <div className="lower-grid"><section className="panel rule-panel"><div className="panel-head"><div><span>HOW IT MOVES</span><h3>Dependencies, not delays</h3></div></div><div className="rule-content"><div className="rule-branch"><span className="rule-dot auto"/><div><strong>Automatic branch</strong><p>Starts as soon as its own dependencies are satisfied.</p></div></div><div className="rule-line"/><div className="rule-branch"><span className="rule-dot manual"/><div><strong>Manual checkpoint</strong><p>Pauses only the actions that depend on it.</p></div></div><div className="rule-line"/><div className="rule-branch"><span className="rule-dot continue"/><div><strong>Everything else continues</strong><p>Contracts, ClickUp, CAD, and files progress independently.</p></div></div></div></section>
      <section className="panel source-panel"><div className="panel-head"><div><span>ACCEPTED INTAKE SOURCES</span><h3>ClickUp plus optional sources</h3></div></div><div className="source-grid">{[['ClickUp form','tasks'],['Office Hub form','inbox'],['Protected webhook','workflow'],['Website / Forms','file']].map(item => <div key={item[0]}><Icon name={item[1]} size={18}/><strong>{item[0]}</strong><span>Normalized into possible projects</span></div>)}</div></section></div>
  </>
}

function IntakeRow({ intake, open }) {
  const completed = intake.workflow.filter(item => ['Completed','Skipped','Rejected'].includes(item.status)).length
  const progress = intake.workflow.length ? Math.round(completed / intake.workflow.length * 100) : 0
  return <button className="intake-row" onClick={open}>
    <span className="intake-ref"><strong>{intake.intakeNumber}</strong><small>{formatDate(intake.createdAt)}</small></span>
    <span className="project-cell"><span className="client-avatar">{initials(intake.clientName)}</span><span><strong>{intake.projectName || 'Untitled request'}</strong><small>{intake.clientName || 'Client pending'}</small></span></span>
    <span><strong>{intake.source}</strong><small>{intake.externalId || 'Direct intake'}</small></span>
    <span className="progress-cell"><span><i style={{width:`${progress}%`}}/></span><small>{completed}/{intake.workflow.length || 10} actions</small></span>
    <Status status={intake.status}/><span className="row-arrow"><Icon name="chevron" size={16}/></span>
  </button>
}

function NewIntake({ demo, onCreated }) {
  const blank = { source:'Office Hub form', clientName:'', contactName:'', contactEmail:'', contactPhone:'', projectName:'', projectType:'', location:'', services:'', landAreaSquareMeters:'', basementFloors:0, groundFloors:1, nonTypicalFloors:0, typicalFloors:0, contractDurationWorkingDays:60, notes:'' }
  const [form, setForm] = useState(blank)
  const [drawing, setDrawing] = useState(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  async function fillDemo() { setForm({...blank, ...demo, services: demo.services.join(', ')}); setDrawing(await makeDemoDrawing()) }
  async function submit(event) {
    event.preventDefault(); setBusy(true); setError('')
    try {
      const payload = new FormData()
      Object.entries(form).forEach(([key,value]) => payload.append(key, value ?? ''))
      if (drawing) payload.append('drawing', drawing)
      const result = await api.createIntake(payload)
      onCreated(result.intake)
    } catch (reason) { setError(reason.message) }
    finally { setBusy(false) }
  }
  const field = (key) => ({ value:form[key], onChange:(event)=>setForm({...form,[key]:event.target.value}) })
  return <div className="intake-create-layout">
    <section className="form-intro"><span className="section-kicker">NEW POSSIBLE PROJECT</span><h2>Capture it once.<br/><em>Let policy do the rest.</em></h2><p>This English form mirrors the ClickUp “New Project” intake. Every complete submission starts immediately.</p><button className="demo-fill" onClick={fillDemo}><Icon name="spark" size={16}/>Fill judge demo</button><div className="form-rail"><div><b>1</b><span><strong>Receive</strong><small>ClickUp form or this mirror</small></span></div><div><b>2</b><span><strong>Calculate</strong><small>Floor-type rates + VAT</small></span></div><div><b>3</b><span><strong>Orchestrate</strong><small>Contract, ClickUp, CAD, email</small></span></div></div></section>
    <form className="intake-form panel" onSubmit={submit}><div className="form-head"><div><span>PROJECT INTAKE</span><h3>Client and opportunity</h3></div><div className="required-note"><i/>Required fields</div></div>{error && <div className="inline-error">{error}</div>}
      <div className="form-section"><span className="form-section-title">CONTACT</span><div className="fields three"><Field label="Client / company" required {...field('clientName')}/><Field label="Contact person" {...field('contactName')}/><Field label="Email" type="email" required {...field('contactEmail')}/><Field label="Phone" {...field('contactPhone')}/><Field label="Intake source" {...field('source')}/><Field label="External reference" {...field('externalId')}/></div></div>
      <div className="form-section"><span className="form-section-title">PROJECT</span><div className="fields two"><Field label="Project name" required {...field('projectName')}/><Field label="Project type" required placeholder="Residential villa" {...field('projectType')}/><Field label="Location" required {...field('location')}/><Field label="Services" required placeholder="Architecture, interiors, authority drawings" {...field('services')}/></div></div>
      <div className="form-section"><span className="form-section-title">LAND & PROJECT COMPONENTS</span><div className="fields four"><Field label="Land area (m²)" type="number" step="0.01" min="1" required {...field('landAreaSquareMeters')}/><Field label="Basement floors" type="number" min="0" required {...field('basementFloors')}/><Field label="Ground floors" type="number" min="0" required {...field('groundFloors')}/><Field label="Non-typical floors" type="number" min="0" required {...field('nonTypicalFloors')}/><Field label="Typical floors" type="number" min="0" required {...field('typicalFloors')}/><Field label="Contract duration (working days)" type="number" min="1" required {...field('contractDurationWorkingDays')}/></div><p className="calculation-note">Price is calculated automatically from the administrator’s rate for each floor type. Project start is the submission date.</p></div>
      <div className="form-section"><span className="form-section-title">LAND BOUNDARIES</span><label className={`upload-zone ${drawing ? 'has-file' : ''}`}><input type="file" required={!drawing} accept=".pdf,.png,.jpg,.jpeg,.dxf" onChange={event => setDrawing(event.target.files[0] || null)}/><span className="upload-icon"><Icon name={drawing ? 'check' : 'upload'} size={22}/></span><span><strong>{drawing ? drawing.name : 'Attach “Land Boundaries”'}</strong><small>{drawing ? formatBytes(drawing.size) : 'Required PDF, image, or DXF · maximum 15 MB'}</small></span></label><label className="wide-field">Notes<textarea rows="4" {...field('notes')} placeholder="Client goals, constraints, or special requirements"/></label></div>
      <div className="form-submit"><div><Icon name="bolt" size={16}/><span><strong>Starts immediately</strong><small>Manual actions pause only their descendants</small></span></div><button className="primary-button" disabled={busy}>{busy ? <span className="spinner"/> : <Icon name="arrow" size={17}/>}Receive & orchestrate</button></div>
    </form>
  </div>
}

function Field({ label, required, ...props }) { return <label>{label}{required && <i>*</i>}<input required={required} {...props}/></label> }

function IntakeDetail({ intake, decide, control, busyKey, back }) {
  const completed = intake.workflow.filter(item => item.status === 'Completed').length
  const terminal = intake.workflow.filter(item => ['Completed','Skipped','Rejected','Failed'].includes(item.status)).length
  const progress = intake.workflow.length ? Math.round(terminal / intake.workflow.length * 100) : 0
  const artifacts = intake.workflow.flatMap(item => item.artifacts || [])
  return <>
    <button className="back-button" onClick={back}>← Back to possible projects</button>
    <section className="detail-hero"><div className="detail-main"><div className="detail-icon"><Icon name="workflow" size={25}/></div><div><span className="section-kicker">{intake.intakeNumber} · {intake.source}</span><h2>{intake.projectName}</h2><p>{intake.clientName} · {intake.location} · {intake.projectType}</p></div></div><div className="detail-state"><Status status={intake.status}/><strong>{intake.projectCode}</strong><span>Official project reference</span><div className="intake-controls">{intake.status==='Paused'?<button className="continue" disabled={!!busyKey} onClick={()=>control('resume',intake.id)}><Icon name="activity" size={14}/>Continue</button>:!['Completed','Stopped'].includes(intake.status)&&<button disabled={!!busyKey} onClick={()=>control('pause',intake.id)}><Icon name="pause" size={14}/>Pause</button>}{!['Completed','Stopped'].includes(intake.status)&&<button className="stop" disabled={!!busyKey} onClick={()=>window.confirm('Stop all remaining actions? Completed external work will not be undone.')&&control('stop',intake.id)}><Icon name="x" size={14}/>Stop</button>}</div></div></section>
    {intake.missingFields.length > 0 && <div className="missing-banner"><Icon name="pause" size={20}/><div><strong>Waiting for intake information</strong><span>{intake.missingFields.join(' · ')}</span></div></div>}
    <section className="detail-stats"><div><span>WORKFLOW PROGRESS</span><strong>{progress}%</strong><div className="large-progress"><i style={{width:`${progress}%`}}/></div></div><div><span>ACTIONS COMPLETED</span><strong>{completed}<small> / {intake.workflow.length}</small></strong></div><div><span>GENERATED EVIDENCE</span><strong>{artifacts.length}<small> files</small></strong></div><div><span>CONTRACT TOTAL</span><strong>{money(intake.pricing?.total)}<small> {intake.pricing?.currency}</small></strong></div></section>
    <div className="detail-layout"><section className="panel workflow-panel"><div className="panel-head"><div><span>DEPENDENCY-AWARE EXECUTION</span><h3>Project onboarding workflow</h3></div><div className="legend"><span><i className="auto"/>Automatic</span><span><i className="manual"/>Manual</span></div></div><div className="workflow-list">{intake.workflow.sort((a,b)=>a.order-b.order).map((item,index) => <WorkflowRow item={item} intake={intake} index={index} key={item.id} decide={decide} busyKey={busyKey}/>)}</div></section>
      <aside className="evidence-panel"><span className="section-kicker">OUTPUT & CONTEXT</span><h3>Everything tied to the intake.</h3><div className="context-list"><div><span>Client</span><strong>{intake.clientName}</strong></div><div><span>Contact</span><strong>{intake.contactName}</strong><small>{intake.contactEmail}</small></div><div><span>Services</span><strong>{intake.services.join(', ')}</strong></div><div><span>Land & floors</span><strong>{money(intake.landAreaSquareMeters)} m² · {intake.pricing?.totalFloors || 0} floors</strong><small>B{intake.basementFloors} · G{intake.groundFloors} · N{intake.nonTypicalFloors} · T{intake.typicalFloors}</small></div><div><span>Pricing</span><strong>{money(intake.pricing?.subtotal)} + {money(intake.pricing?.vatAmount)} VAT</strong><small>{intake.pricing?.currency} · {intake.contractDurationWorkingDays} working days</small></div></div><div className="evidence-files"><span>GENERATED ARTIFACTS</span>{artifacts.length ? artifacts.map(item => <a href={item.downloadUrl} target="_blank" rel="noreferrer" key={item.id}><Icon name="file" size={16}/><span><strong>{item.name}</strong><small>{formatBytes(item.size)}</small></span><Icon name="download" size={14}/></a>) : <p>Artifacts appear as automatic branches complete.</p>}</div><div className="cad-note"><Icon name="cad" size={18}/><span><strong>CAD uses source geometry</strong>Land area never defines the drawing; an unvalidated PDF stops or uses the prepared GPT handoff.</span></div></aside>
    </div>
  </>
}

function WorkflowRow({ item, intake, index, decide, busyKey }) {
  const waiting = item.status === 'AwaitingApproval'
  const icon = item.status === 'Completed' ? 'check' : item.status === 'Running' ? 'activity' : item.status === 'Failed' ? 'x' : waiting ? 'shield' : item.status === 'Skipped' ? 'pause' : 'clock'
  return <div className={`workflow-row ${slug(item.status)}`}><div className="workflow-rail"><span><Icon name={icon} size={15}/></span>{index < intake.workflow.length-1 && <i/>}</div><div className="workflow-body"><div className="workflow-title"><div><span>{item.connectorId.toUpperCase()} · STEP {String(index+1).padStart(2,'0')}</span><h4>{item.title}</h4></div><div><Mode mode={item.mode}/><Status status={item.status}/></div></div><p>{item.detail || item.description}</p>{item.dependsOn.length > 0 && <div className="dependencies"><span>AFTER</span>{item.dependsOn.map(dep => <b key={dep}>{friendlyAction(dep)}</b>)}</div>}{item.artifacts?.length > 0 && <div className="inline-artifacts">{item.artifacts.map(file => <a href={file.downloadUrl} target="_blank" rel="noreferrer" key={file.id}><Icon name="download" size={13}/>{file.name}</a>)}</div>}{waiting && <div className="decision-bar"><div><Icon name="shield" size={17}/><span><strong>Administrator decision required</strong><small>Independent branches have continued.</small></span></div><button className="reject" disabled={!!busyKey} onClick={()=>decide('reject',intake.id,item.id)}>Reject</button><button className="approve" disabled={!!busyKey} onClick={()=>decide('approve',intake.id,item.id)}>{busyKey === `approve-${item.id}` ? <span className="spinner dark"/> : <Icon name="check" size={15}/>}Approve & continue</button></div>}{item.status === 'Failed' && <button className="retry-button" onClick={()=>decide('retry',intake.id,item.id)} disabled={!!busyKey}><Icon name="refresh" size={14}/>Retry action</button>}</div></div>
}

function Approvals({ approvals, decide, busyKey, openIntake }) {
  return <><PageIntro kicker="ADMINISTRATOR CHECKPOINTS" title="Approve only what needs judgment." body="Automatic work continues around each checkpoint. A decision resumes only the dependent branch." stat={approvals.length} statLabel="waiting decisions"/>{approvals.length ? <div className="approval-grid">{approvals.map(({intake,item}) => <article className="approval-card" key={item.id}><div className="approval-top"><span className="critical-icon"><Icon name="shield" size={20}/></span><Risk risk={item.risk}/></div><span className="approval-project">{intake.intakeNumber} · {intake.projectCode}</span><h3>{item.title}</h3><p>{item.description}</p><div className="approval-context"><span><small>PROJECT</small><strong>{intake.projectName}</strong></span><span><small>CLIENT</small><strong>{intake.clientName}</strong></span><span><small>VALUE</small><strong>{money(intake.pricing?.total)} {intake.pricing?.currency}</strong></span></div><div className="approval-buttons"><button onClick={()=>openIntake(intake)}><Icon name="eye" size={15}/>Inspect workflow</button><button className="reject" onClick={()=>decide('reject',intake.id,item.id)} disabled={!!busyKey}>Reject</button><button className="approve" onClick={()=>decide('approve',intake.id,item.id)} disabled={!!busyKey}><Icon name="check" size={15}/>Approve</button></div></article>)}</div> : <Empty title="Approval queue is clear" body="Automatic workflows are running or every current checkpoint has been decided."/>}</>
}

function Policies({ initial, saved }) {
  const [policies, setPolicies] = useState(Object.fromEntries(initial.map(item => [item.action,item.mode])))
  const [busy, setBusy] = useState(false)
  function allAutomatic() { setPolicies(Object.fromEntries(initial.map(item => [item.action,'Automatic']))) }
  function balanced() { setPolicies(Object.fromEntries(initial.map(item => [item.action,item.action==='contract.send'?'Manual':'Automatic']))) }
  async function save() { setBusy(true); try { await api.updatePolicies(policies); await saved() } finally { setBusy(false) } }
  return <><PageIntro kicker="POLICY ENGINE" title="Decide once. Let every intake follow it." body="Each action can run automatically, wait for an administrator, or be omitted. Changes apply to future intakes and are preserved in their audit evidence."/><div className="policy-toolbar"><div><button onClick={balanced}><Icon name="shield" size={15}/>Balanced defaults</button><button onClick={allAutomatic}><Icon name="bolt" size={15}/>Set everything automatic</button></div><button className="primary-button" onClick={save} disabled={busy}>{busy ? <span className="spinner"/> : <Icon name="check" size={15}/>}Save policies</button></div><section className="panel policy-table"><div className="policy-head"><span>Action</span><span>Dependencies</span><span>Risk</span><span>Execution policy</span></div>{initial.map(item => <div className="policy-row" key={item.action}><span><span className={`policy-icon ${item.connectorId}`}><Icon name={connectorIcon(item.connectorId)} size={17}/></span><span><strong>{item.title}</strong><small>{item.action}</small></span></span><span className="policy-deps">{item.dependsOn.length ? item.dependsOn.map(dep=><b key={dep}>{friendlyAction(dep)}</b>) : <i>Entry point</i>}</span><Risk risk={item.risk}/><div className="mode-control">{['Automatic','Manual','Disabled'].map(mode => <button className={policies[item.action]===mode?`active ${mode.toLowerCase()}`:''} onClick={()=>setPolicies({...policies,[item.action]:mode})} key={mode}>{mode==='Automatic'&&<Icon name="bolt" size={12}/>} {mode}</button>)}</div></div>)}</section></>
}

function Connectors({ initial, notify, changed }) {
  const [connectors,setConnectors]=useState(initial); const [selected,setSelected]=useState(null); const [testing,setTesting]=useState('')
  async function test(id){setTesting(id);try{const result=await api.testConnector(id);setConnectors(items=>items.map(item=>item.id===id?result:item));notify(`${result.name}: ${result.healthDetail}`)}catch(reason){notify(reason.message)}finally{setTesting('')}}
  return <><PageIntro kicker="ADAPTER LAYER" title="Connect the systems the office already trusts." body="Demo adapters produce inspectable evidence. Live mode uses encrypted credentials and the administrator’s endpoints." stat={connectors.filter(item=>item.enabled).length} statLabel="enabled systems"/><div className="connector-grid">{connectors.map(connector=><article className={`connector-card ${!connector.enabled?'disabled':''}`} key={connector.id}><div className="connector-top"><span className={`connector-icon ${connector.id}`}><Icon name={connector.icon} size={21}/></span><span className={`health ${slug(connector.health)}`}><i/>{connector.health}</span></div><small>{connector.category}</small><h3>{connector.name}</h3><p>{connector.description}</p><div className="connector-meta"><span>{connector.actions.length} actions</span><Mode mode={connector.mode}/></div><div className="connector-buttons"><button onClick={()=>test(connector.id)} disabled={testing===connector.id}>{testing===connector.id?<span className="spinner small"/>:<Icon name="refresh" size={14}/>}Test</button><button className="dark" onClick={()=>setSelected(connector)}>Configure</button></div></article>)}</div>{selected&&<ConnectorModal connector={selected} close={()=>setSelected(null)} save={async updated=>{setConnectors(items=>items.map(item=>item.id===updated.id?updated:item));setSelected(null);notify(`${updated.name} saved`);await changed()}}/>}</>
}

function ConnectorModal({connector,close,save}) {
  const [mode,setMode]=useState(connector.mode);const [enabled,setEnabled]=useState(connector.enabled);const [settings,setSettings]=useState(connector.settings||{});const [secret,setSecret]=useState('');const [busy,setBusy]=useState(false)
  async function submit(event){event.preventDefault();setBusy(true);try{await save(await api.updateConnector(connector.id,{enabled,mode,settings,secret:secret||null}))}finally{setBusy(false)}}
  return <div className="modal-backdrop" onMouseDown={event=>event.target===event.currentTarget&&close()}><form className="modal" onSubmit={submit}><button type="button" className="modal-close" onClick={close}><Icon name="x" size={17}/></button><span className={`connector-icon ${connector.id}`}><Icon name={connector.icon} size={21}/></span><span className="section-kicker">CONNECTOR SETTINGS</span><h2>{connector.name}</h2><p>{connector.description}</p><div className="toggle-row"><span><strong>Connector enabled</strong><small>Allow policy-controlled actions to use it</small></span><button type="button" className={`switch ${enabled?'on':''}`} onClick={()=>setEnabled(!enabled)}><i/></button></div><label className="modal-field">Execution mode<div className="segment"><button type="button" className={mode==='Demo'?'active':''} onClick={()=>setMode('Demo')}>Demo evidence</button><button type="button" className={mode==='Live'?'active':''} onClick={()=>setMode('Live')}>Live system</button></div></label>{connector.fields.map(field=><label className="modal-field" key={field.key}>{field.label}<input type={field.secret?'password':field.type} value={field.secret?secret:(settings[field.key]||'')} placeholder={field.secret&&connector.secretConfigured?'Saved securely · enter to replace':field.placeholder} onChange={event=>field.secret?setSecret(event.target.value):setSettings({...settings,[field.key]:event.target.value})}/></label>)}<div className="secure-note"><Icon name="lock" size={15}/>Secrets are encrypted and never returned to the browser or included in AI prompts.</div><button className="primary-button full" disabled={busy}>{busy?<span className="spinner"/>:<Icon name="check" size={16}/>}Save connector</button></form></div>
}

function Audit(){const [events,setEvents]=useState([]);useEffect(()=>{api.audit().then(setEvents).catch(()=>{})},[]);return <><PageIntro kicker="ACCOUNTABILITY" title="Every intake, policy, decision, and result." body="The audit stream records who or what initiated an action and the outcome that followed."/><section className="panel audit-panel"><div className="audit-head"><span>Time</span><span>Event</span><span>Actor</span><span>Target</span><span>Outcome</span></div>{events.map(event=><div className="audit-row" key={event.id}><span>{formatDate(event.timestamp)}<small>{formatTime(event.timestamp)}</small></span><span><strong>{event.event}</strong><small>{event.detail}</small></span><span>{event.actor}</span><span>{event.target}</span><b>{event.outcome}</b></div>)}</section></>}

function Settings({initial,saved}) {
  const [form,setForm]=useState({...initial,openAiApiKey:''}); const [busy,setBusy]=useState(false)
  const price=(key)=>({type:'number',step:'0.01',min:'0',value:form.pricing[key],onChange:event=>setForm({...form,pricing:{...form.pricing,[key]:Number(event.target.value)}})})
  async function submit(event){event.preventDefault();setBusy(true);try{await api.updateSettings({organizationName:form.organizationName,demoMode:form.demoMode,plannerMode:form.plannerMode,model:form.model,reasoningEffort:form.reasoningEffort,namedPaths:form.namedPaths,pricing:form.pricing,openAiApiKey:form.openAiApiKey||null});await saved()}finally{setBusy(false)}}
  return <><PageIntro kicker="ORGANIZATION SETTINGS" title="Portable by configuration." body="Change paths, currency, and pricing policy without rewriting the workflow."/><form className="settings-layout" onSubmit={submit}>
    <section className="panel settings-card"><div className="panel-head"><div><span>IDENTITY & AI</span><h3>Organization intelligence</h3></div></div><div className="settings-fields"><Field label="Organization name" value={form.organizationName} onChange={event=>setForm({...form,organizationName:event.target.value})}/><label>Planner mode<select value={form.plannerMode} onChange={event=>setForm({...form,plannerMode:event.target.value})}><option>Demo</option><option>OpenAI</option></select></label><label>Model<select value={form.model} onChange={event=>setForm({...form,model:event.target.value})}><option>gpt-5.6-sol</option><option>gpt-5.6-terra</option><option>gpt-5.6-luna</option></select></label><label>Reasoning effort<select value={form.reasoningEffort} onChange={event=>setForm({...form,reasoningEffort:event.target.value})}>{['none','low','medium','high','xhigh','max'].map(item=><option key={item}>{item}</option>)}</select></label><Field label="OpenAI API key" type="password" placeholder={initial.openAiConfigured?'Saved securely · enter to replace':'Optional for non-CAD AI features'} value={form.openAiApiKey} onChange={event=>setForm({...form,openAiApiKey:event.target.value})}/></div></section>
    <section className="panel settings-card"><div className="panel-head"><div><span>PRICING POLICY</span><h3>Floor-type rates</h3></div></div><div className="settings-fields"><Field label="Currency" value={form.pricing.currency} onChange={event=>setForm({...form,pricing:{...form.pricing,currency:event.target.value.toUpperCase()}})}/><Field label="Basement rate / m²" {...price('basementRatePerSquareMeter')}/><Field label="Ground rate / m²" {...price('groundRatePerSquareMeter')}/><Field label="Non-typical rate / m²" {...price('nonTypicalRatePerSquareMeter')}/><Field label="Typical rate / m²" {...price('typicalRatePerSquareMeter')}/><Field label="VAT %" {...price('vatPercent')}/></div></section>
    <section className="panel settings-card"><div className="panel-head"><div><span>NAMED STORAGE</span><h3>Configured tool roots</h3></div></div><div className="path-fields">{Object.entries(form.namedPaths).filter(([key])=>key!=='TemplatesRoot').map(([key,value])=><label key={key}><span><strong>{key}</strong><small>{pathHelp(key)}</small></span><input value={value} onChange={event=>setForm({...form,namedPaths:{...form.namedPaths,[key]:event.target.value}})}/></label>)}</div></section>
    <button className="primary-button save-settings" disabled={busy}>{busy?<span className="spinner"/>:<Icon name="check" size={16}/>}Save settings</button>
  </form></>
}

function PageIntro({kicker,title,body,stat,statLabel}){return <section className="page-intro"><div><span className="section-kicker">{kicker}</span><h2>{title}</h2><p>{body}</p></div>{stat!==undefined&&<div className="intro-stat"><strong>{stat}</strong><span>{statLabel}</span></div>}</section>}
function Metric({label,value,icon,tone,detail}){return <div className={`metric ${tone}`}><span><Icon name={icon} size={19}/></span><div><small>{label}</small><strong>{String(value).padStart(2,'0')}</strong><p>{detail}</p></div></div>}
function Status({status}){return <span className={`status ${slug(status)}`}><i/>{statusCopy[status]||friendlyStatus(status)}</span>}
function Mode({mode}){return <span className={`mode ${slug(mode)}`}>{mode==='Automatic'&&<Icon name="bolt" size={11}/>} {mode}</span>}
function Risk({risk}){return <span className={`risk ${slug(risk)}`}>{risk}</span>}
function Empty({title,body,action}){return <div className="empty"><span><Icon name="inbox" size={25}/></span><h3>{title}</h3><p>{body}</p>{action&&<button onClick={action}>Create intake</button>}</div>}
function AuthScreen({configured,onAuthenticated}){
  const [username,setUsername]=useState('');const [password,setPassword]=useState('');const [confirm,setConfirm]=useState('');const [error,setError]=useState('');const [busy,setBusy]=useState(false)
  async function submit(event){event.preventDefault();setError('');if(!configured&&password!==confirm){setError('Passwords do not match.');return}setBusy(true);try{const result=configured?await api.login(username,password):await api.setupAdmin(username,password);onAuthenticated(result)}catch(reason){setError(reason.status===401?'Incorrect administrator username or password.':reason.message)}finally{setBusy(false)}}
  return <div className="auth-shell"><section className="auth-brand"><div className="brand-mark"><i/><i/><i/></div><span>NOONARCH OFFICE HUB</span><h1>Professional-office automation,<br/><em>under administrator control.</em></h1><p>Contracts, project delivery, CAD, and communications remain protected behind one local administrator account.</p></section><form className="auth-card" onSubmit={submit}><span className="section-kicker">{configured?'ADMINISTRATOR SIGN IN':'FIRST-RUN SECURITY'}</span><h2>{configured?'Welcome back.':'Create the administrator.'}</h2><p>{configured?'Sign in to view and control possible projects.':'This account is stored only on this computer. Use at least 10 characters for the password.'}</p>{error&&<div className="inline-error">{error}</div>}<label>Administrator username<input autoFocus autoComplete="username" value={username} onChange={event=>setUsername(event.target.value)} required minLength="3"/></label><label>Password<input type="password" autoComplete={configured?'current-password':'new-password'} value={password} onChange={event=>setPassword(event.target.value)} required minLength="10"/></label>{!configured&&<label>Confirm password<input type="password" autoComplete="new-password" value={confirm} onChange={event=>setConfirm(event.target.value)} required minLength="10"/></label>}<button className="primary-button full" disabled={busy}>{busy?<span className="spinner"/>:<Icon name="lock" size={16}/>} {configured?'Sign in':'Create administrator & enter'}</button><small>Session expires after 8 hours of inactivity.</small></form></div>
}
function Loading({error,retry}){return <div className="loading"><div className="brand-mark"><i/><i/><i/></div><strong>NoonArch Office Hub</strong><div className="loading-line"><i/></div>{error&&<><p>{error}</p><button onClick={retry}>Retry</button></>}</div>}
function initials(value=''){return value.split(/\s+/).filter(Boolean).slice(0,2).map(part=>part[0]).join('').toUpperCase()||'NH'}
function slug(value=''){return value.replace(/([a-z])([A-Z])/g,'$1-$2').replace(/\s+/g,'-').toLowerCase()}
function friendlyStatus(value=''){return statusCopy[value]||value.replace(/([a-z])([A-Z])/g,'$1 $2')}
function friendlyAction(value=''){return value.split('.').slice(-1)[0].replace(/_/g,' ')}
function connectorIcon(id){return {intake:'inbox',pricing:'erp',contracts:'contract',files:'folder',clickup:'tasks',autocad:'cad',odoo:'erp',whatsapp:'mail',email:'mail'}[id]||'spark'}
function pathHelp(key){return {ProjectsRoot:'Fallback Office Hub workspace',ExportsRoot:'Optional exported evidence',ContractTemplate:'Used only by the demo Contracts adapter',ContractsToolRoot:'Reference to the installed Contracts tool',ClickUpToolRoot:'Reference to the installed ClickUp tool',AutoCadToolRoot:'Reference to the installed AutoCAD agent'}[key]||'Local configuration path'}
function money(value){return new Intl.NumberFormat('en-US',{maximumFractionDigits:0}).format(value||0)}
function formatDate(value){return new Intl.DateTimeFormat('en',{day:'2-digit',month:'short'}).format(new Date(value))}
function formatTime(value){return new Intl.DateTimeFormat('en',{hour:'2-digit',minute:'2-digit'}).format(new Date(value))}
function formatBytes(value){if(value<1024)return`${value} B`;if(value<1048576)return`${(value/1024).toFixed(1)} KB`;return`${(value/1048576).toFixed(1)} MB`}
async function makeDemoDrawing(){const response=await fetch('/sample-data/Land%20Boundaries.pdf');if(!response.ok)throw new Error('The bundled Land Boundaries sample could not be loaded.');return new File([await response.blob()],'Land Boundaries.pdf',{type:'application/pdf'})}
