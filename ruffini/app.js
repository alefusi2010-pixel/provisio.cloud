// Diario verifiche Ruffini: calendario, back office e test. Tutti i dati arrivano dalle API in ./api (SQL Server sul VPS).
{
const MATERIE=[
 {id:"ita",n:"Italiano",c:"#1d4ed8"},{id:"lat",n:"Latino",c:"#7c3aed"},{id:"ing",n:"Inglese",c:"#db2777"},
 {id:"sto",n:"Storia",c:"#b45309"},{id:"fil",n:"Filosofia",c:"#0e7490"},{id:"mat",n:"Matematica",c:"#dc2626"},
 {id:"fis",n:"Fisica",c:"#ea580c"},{id:"sci",n:"Scienze naturali",c:"#15803d"},{id:"art",n:"Disegno e storia dell'arte",c:"#a16207"},
 {id:"mot",n:"Scienze motorie",c:"#475569"},{id:"rel",n:"Religione / Alternativa",c:"#6b7280"},{id:"civ",n:"Educazione civica",c:"#0f766e"}];
const M=Object.fromEntries(MATERIE.map(m=>[m.id,m]));
const matOf=id=>M[id]||{id,n:id,c:"#6b7280"};
const esc=s=>String(s??"").replace(/[&<>"']/g,c=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c]));
const $=id=>document.getElementById(id);
const pad=n=>String(n).padStart(2,"0");
const iso=d=>d.getFullYear()+"-"+pad(d.getMonth()+1)+"-"+pad(d.getDate());
const parseIso=s=>{const[y,m,d]=String(s).slice(0,10).split("-").map(Number);return new Date(y,m-1,d)};
const TODAY=iso(new Date());
const fmtLong=s=>parseIso(s).toLocaleDateString("it-IT",{weekday:"long",day:"numeric",month:"long"});
const fmtShort=s=>parseIso(s).toLocaleDateString("it-IT",{day:"2-digit",month:"2-digit",year:"numeric"});
const fmtTs=s=>s?new Date(String(s).endsWith("Z")?s:s+"Z").toLocaleDateString("it-IT"):"";
const daysTo=s=>Math.round((parseIso(s)-parseIso(TODAY))/864e5);
let PASS=60,NQ=20;

/* ---------- API ---------- */
const BASE=location.pathname.endsWith("/")?location.pathname:(/\.\w+$/.test(location.pathname)?location.pathname.replace(/[^/]*$/,""):location.pathname+"/");
async function api(path,opts={}){
  const o={...opts,headers:{...(opts.body&&!(opts.body instanceof FormData)?{"Content-Type":"application/json"}:{}),...(opts.headers||{})}};
  if(o.body&&!(o.body instanceof FormData)&&typeof o.body!=="string")o.body=JSON.stringify(o.body);
  const r=await fetch(BASE+"api/"+path,o);
  let j=null;try{j=await r.json()}catch(e){}
  if(!r.ok)throw new Error(j?.errori?.[0]||("Errore "+r.status));
  return j;
}
const post=(p,b)=>api(p,{method:"POST",body:b??{}});

const S={eventi:[],materiali:[],mine:[],tutti:[],claude:true,month:new Date(new Date().getFullYear(),new Date().getMonth(),1),sel:null,view:"cal",sub:"ev",editEv:null,test:null,busy:{}};
const LS={get(k,d){try{return localStorage.getItem(k)??d}catch(e){return d}},set(k,v){try{localStorage.setItem(k,v)}catch(e){}},del(k){try{localStorage.removeItem(k)}catch(e){}}};
let studente=LS.get("ruffini_studente","");

$("todayLbl").textContent="Oggi: "+fmtLong(TODAY);
const opts=sel=>{sel.innerHTML=MATERIE.map(m=>`<option value="${m.id}">${esc(m.n)}</option>`).join("")};
opts($("evMat"));opts($("mMat"));
$("legend").innerHTML=MATERIE.map(m=>`<span><i style="background:${m.c}"></i>${esc(m.n)}</span>`).join("")+'<span><i style="border:1.5px solid var(--ink)"></i>contorno = interrogazione</span>';

/* ---------- stato dei materiali per lo studente ---------- */
function statoMat(mid){
  const t=S.mine.filter(x=>x.materialeId===mid&&x.stato==="CORRETTO").sort((a,b)=>String(a.iniziatoIl).localeCompare(String(b.iniziatoIl)));
  if(!t.length)return{k:"todo",l:"Da fare"};
  const last=t[t.length-1],best=Math.max(...t.map(x=>x.percentuale));
  if(!last.superato)return{k:"ko",l:"Da ripetere ("+last.percentuale+"%)",last};
  return{k:"ok",l:"Superato "+best+"%",best};
}
const tagTipo=t=>t==="verifica"?'<span class="tag v">Verifica</span>':'<span class="tag int">Interrogazione</span>';
const pronti=()=>S.materiali.filter(m=>m.stato==="PRONTO");
const matsForEv=ev=>pronti().filter(m=>m.eventoId===ev.id);

/* ---------- caricamento ---------- */
async function loadEventi(){S.eventi=await api("eventi")}
async function loadMateriali(){S.materiali=await api("materiali")}
async function loadMine(){S.mine=await api("tentativi?studente="+encodeURIComponent(studente||"Studente"))}
async function loadTutti(){S.tutti=await api("tentativi")}
async function loadAll(){
  try{const st=await api("stato");S.claude=st.claude;PASS=st.soglia;NQ=st.domandePerTest;
    await Promise.all([loadEventi(),loadMateriali(),loadMine(),loadTutti()]);}
  catch(e){sysNote("Impossibile leggere i dati: "+e.message)}
  render();pollPrep();
}
let prepTimer=null;
// lo stato delle schede si aggiorna sempre: ogni 4 s mentre qualcosa è in preparazione, altrimenti ogni 30 s e quando si torna sulla pagina
function pollPrep(){clearTimeout(prepTimer);const busy=S.materiali.some(m=>m.stato==="IN_PREPARAZIONE");prepTimer=setTimeout(refreshMat,busy?4000:30000)}
async function refreshMat(){const prima=JSON.stringify(S.materiali);try{await loadMateriali()}catch(e){}if(JSON.stringify(S.materiali)!==prima){if(!S.test)render();else renderMatList()}pollPrep()}
document.addEventListener("visibilitychange",()=>{if(!document.hidden)refreshMat()});

/* ---------- navigazione ---------- */
document.querySelectorAll("nav button").forEach(b=>b.onclick=()=>go(b.dataset.v));
function go(v){S.view=v;S.test=null;document.querySelectorAll("nav button").forEach(b=>b.setAttribute("aria-selected",b.dataset.v===v));
  ["cal","test","bo"].forEach(x=>$("v-"+x).hidden=x!==v);render();window.scrollTo(0,0)}
document.querySelectorAll(".subtabs button").forEach(b=>b.onclick=()=>{S.sub=b.dataset.s;document.querySelectorAll(".subtabs button").forEach(x=>x.setAttribute("aria-selected",x===b));["ev","mat","ris"].forEach(x=>$("s-"+x).hidden=x!==S.sub);if(S.sub==="ris")loadTutti().then(renderRis).catch(()=>{})});
$("prevM").onclick=()=>{S.month=new Date(S.month.getFullYear(),S.month.getMonth()-1,1);renderCal()};
$("nextM").onclick=()=>{S.month=new Date(S.month.getFullYear(),S.month.getMonth()+1,1);renderCal()};

/* ---------- disegno ---------- */
function render(){renderRetakes();renderCal();renderUpcoming();renderDay();if(S.view==="test"&&!S.test)renderTests();renderEvTable();renderMatList();renderRis();fillEvSelect()}

function renderRetakes(){
  const ko=pronti().filter(m=>statoMat(m.id).k==="ko");
  $("retakes").innerHTML=S.test?"":ko.map(m=>`<div class="alert"><div><b>Ripetizione obbligatoria</b> · ${esc(matOf(m.materia).n)}: ${esc(m.titolo)}. Ultimo punteggio ${statoMat(m.id).last.percentuale}% (serve più del ${PASS}%).</div><button class="btn red" data-start="${m.id}">Ripeti il test</button></div>`).join("");
}

function renderCal(){
  const y=S.month.getFullYear(),mo=S.month.getMonth();
  $("monthLbl").textContent=S.month.toLocaleDateString("it-IT",{month:"long",year:"numeric"});
  const first=new Date(y,mo,1),off=(first.getDay()+6)%7,start=new Date(y,mo,1-off);
  const byDay={};S.eventi.forEach(e=>{const k=String(e.data).slice(0,10);(byDay[k]=byDay[k]||[]).push(e)});
  let h=["Lun","Mar","Mer","Gio","Ven","Sab","Dom"].map(d=>`<div class="dow">${d}</div>`).join("");
  const weeks=Math.ceil((off+new Date(y,mo+1,0).getDate())/7);
  for(let i=0;i<weeks*7;i++){const d=new Date(start.getFullYear(),start.getMonth(),start.getDate()+i),k=iso(d),evs=byDay[k]||[];
    const cls=["day",d.getMonth()!==mo?"out":"",d.getDay()%6===0?"we":"",k===TODAY?"tod":"",k===S.sel?"sel":""].join(" ");
    h+=`<button class="${cls}" data-day="${k}" aria-label="${esc(fmtLong(k))}, ${evs.length} impegni"><span class="dn"><span>${d.getDate()}</span></span>${evs.slice(0,3).map(e=>`<span class="chip ${e.tipo==="verifica"?"":"i"}" style="${e.tipo==="verifica"?"background:":"border-color:"}${matOf(e.materia).c}" title="${esc(matOf(e.materia).n)}">${esc(matOf(e.materia).n)}</span>`).join("")}${evs.length>3?`<span class="more">+${evs.length-3}</span>`:""}</button>`}
  $("cal").innerHTML=h;
}

function evCard(e,showDate){
  const m=matOf(e.materia),dt=daysTo(e.data),mats=matsForEv(e);
  return `<div class="ev" style="--c:${m.c}">${showDate?`<div class="when">${parseIso(e.data).getDate()}<small>${parseIso(e.data).toLocaleDateString("it-IT",{month:"short"})}</small></div>`:"<div></div>"}
  <div><b>${esc(m.n)}</b> ${tagTipo(e.tipo)}<div class="small">${esc(e.argomento||"")}</div>${e.note?`<div class="small muted">${esc(e.note)}</div>`:""}
  <div class="small muted">${dt===0?"Oggi":dt===1?"Domani":dt>0?"Tra "+dt+" giorni":"Passata"}</div>
  ${mats.map(x=>{const st=statoMat(x.id);return `<div style="margin-top:6px;display:flex;gap:8px;flex-wrap:wrap;align-items:center"><span class="small">${esc(x.titolo)}</span><span class="tag ${st.k}">${esc(st.l)}</span><button class="btn sm ${st.k==="ko"?"red":"pri"}" data-start="${x.id}">${st.k==="todo"?"Fai il test":st.k==="ko"?"Ripeti":"Rifai"}</button></div>`}).join("")}</div></div>`;
}
function renderUpcoming(){
  const up=S.eventi.filter(e=>{const d=daysTo(e.data);return d>=0&&d<=30}).sort((a,b)=>String(a.data).localeCompare(String(b.data)));
  $("upcoming").innerHTML=up.length?up.map(e=>evCard(e,true)).join(""):`<div class="empty">Nessuna interrogazione o verifica nei prossimi 30 giorni.<br>Aggiungile dal Back office.</div>`;
}
function renderDay(){
  const p=$("dayPanel");if(!S.sel){p.hidden=true;return}
  const evs=S.eventi.filter(e=>String(e.data).slice(0,10)===S.sel);p.hidden=false;p.style.marginBottom="24px";
  p.innerHTML=`<div class="calhead"><h3 style="margin:0;text-transform:capitalize">${esc(fmtLong(S.sel))}</h3><button class="btn sm" id="closeDay" aria-label="Chiudi">✕</button></div><div class="list">${evs.length?evs.map(e=>evCard(e,false)).join(""):'<div class="empty">Nessun impegno in questo giorno.</div>'}</div>`;
  $("closeDay").onclick=()=>{S.sel=null;renderCal();renderDay()};
}
$("cal").addEventListener("click",e=>{const b=e.target.closest("[data-day]");if(!b)return;S.sel=b.dataset.day;renderCal();renderDay();if(innerWidth<860)$("dayPanel").scrollIntoView({behavior:"smooth",block:"start"})});
document.addEventListener("click",e=>{const b=e.target.closest("[data-start]");if(b)startTest(+b.dataset.start)});

function renderTests(){
  const v=$("v-test"),ready=pronti();
  const nome=`<div class="panel" style="margin-bottom:20px;display:flex;flex-wrap:wrap;gap:10px;align-items:flex-end"><label style="flex:1;min-width:200px">Il tuo nome<input id="stuName" value="${esc(studente)}" placeholder="es. Marco" autocomplete="given-name"></label><button class="btn" id="stuSave">Salva</button><span class="small muted" style="flex-basis:100%">Serve a tenere separati i tuoi risultati. Resta salvato su questo dispositivo.</span></div>`;
  if(!ready.length){v.innerHTML=`<h2>I miei test</h2>${nome}<div class="empty">Non ci sono ancora test pronti. Quando nel Back office vengono caricate le pagine da studiare e preparate le domande, i test compaiono qui.</div>`;bindName();return}
  const order={ko:0,todo:1,ok:2};
  const evById=Object.fromEntries(S.eventi.map(e=>[e.id,e]));
  ready.sort((a,b)=>order[statoMat(a.id).k]-order[statoMat(b.id).k]||String((evById[a.eventoId]||{}).data||"9").localeCompare(String((evById[b.eventoId]||{}).data||"9")));
  const storico=S.mine.filter(t=>t.stato==="CORRETTO");
  v.innerHTML=`<h2>I miei test</h2>${nome}<p class="muted">Ogni test ha ${NQ} domande aperte sulle pagine da studiare. Con un punteggio pari o inferiore al ${PASS}% il test va ripetuto.</p><div class="mats">${ready.map(m=>{const st=statoMat(m.id),ev=evById[m.eventoId],n=storico.filter(x=>x.materialeId===m.id).length,np=(m.pagine||"").split(",").filter(Boolean).length;
    return `<div class="mat" style="--c:${matOf(m.materia).c}"><div><b style="font-family:Outfit">${esc(matOf(m.materia).n)}</b> <span class="tag ${st.k}">${esc(st.l)}</span></div><h3>${esc(m.titolo)}</h3>
    <div class="small muted">${ev?esc((ev.tipo==="verifica"?"Verifica":"Interrogazione")+" del "+fmtShort(ev.data)):"Nessuna data collegata"} · ${np} file · ${n} tentativi</div>
    ${riepilogoBox(m)}
    <div class="acts"><button class="btn ${st.k==="ko"?"red":"pri"}" data-start="${m.id}">${st.k==="todo"?"Inizia il test":st.k==="ko"?"Ripeti il test (obbligatorio)":"Rifai il test"}</button></div></div>`}).join("")}</div>
    ${storico.length?`<div class="panel" style="margin-top:24px"><h3>Storico</h3><div class="scroll"><table><thead><tr><th>Data</th><th>Test</th><th>Punteggio</th><th>Esito</th><th></th></tr></thead><tbody>${storico.map(t=>`<tr><td class="n">${esc(fmtTs(t.iniziatoIl))}</td><td>${esc(matOf(t.materia).n)}: ${esc(t.titolo)}</td><td class="n">${t.percentuale}%</td><td>${t.superato?'<span class="tag ok">Superato</span>':'<span class="tag ko">Da ripetere</span>'}</td><td><button class="btn sm" data-vedi="${t.id}">Correzione</button></td></tr>`).join("")}</tbody></table></div></div>`:""}`;
  bindName();
}
function bindName(){const b=$("stuSave");if(!b)return;b.onclick=async()=>{studente=$("stuName").value.trim();LS.set("ruffini_studente",studente);try{await loadMine()}catch(e){}render()}}
document.addEventListener("click",async e=>{const b=e.target.closest("[data-vedi]");if(!b)return;try{const t=await api("test/"+b.dataset.vedi);showResultFrom(t)}catch(err){sysNote(err.message)}});

/* ---------- test ---------- */
async function startTest(mid){
  if(!S.claude){sysNote("Sul server manca la chiave di Claude: i test non possono essere corretti.");return}
  if(!studente){go("test");sysNote("Scrivi prima il tuo nome e premi Salva.");$("stuName")?.focus();return}
  let r;try{r=await post("test/inizia",{materialeId:mid,studente})}catch(e){sysNote(e.message);return}
  const t={id:r.id,mid,titolo:r.titolo,materia:r.materia,domande:r.domande,ans:r.domande.map(()=>""),cur:0,phase:"q"};
  go("test");S.test=t;showTest();
}
function draftKey(){return "ruffini_bozza_"+S.test.id}
function saveDraft(){LS.set(draftKey(),JSON.stringify(S.test.ans))}
function showTest(){
  const t=S.test,v=$("v-test");renderRetakes();
  if(t.phase==="q"){const n=t.domande.length,done=t.ans.filter(a=>a.trim()).length;
    v.innerHTML=`<div class="q"><div class="small muted">${esc(matOf(t.materia).n)} · ${esc(t.titolo)}</div>
    <h2 style="margin:4px 0 0">Domanda ${t.cur+1} di ${n}</h2><div class="qbar"><i style="width:${done/n*100}%"></i></div>
    <div class="qcard paper"><div class="qtext">${esc(t.domande[t.cur])}</div><label for="ansBox" class="small muted" style="font-weight:400">La tua risposta (spiega il ragionamento, come in un'interrogazione)</label><textarea id="ansBox">${esc(t.ans[t.cur])}</textarea></div>
    <div class="qnav"><button class="btn" id="qPrev" ${t.cur===0?"disabled":""}>‹ Precedente</button><button class="btn" id="qExit">Esci</button>${t.cur<n-1?'<button class="btn pri" id="qNext">Successiva ›</button>':'<button class="btn pri" id="qEnd">Consegna il test</button>'}</div>
    <div id="confirmBox"></div>
    <div class="dots">${t.domande.map((_,i)=>`<button class="${t.ans[i].trim()?"done":""} ${i===t.cur?"cur":""}" data-q="${i}" aria-label="Domanda ${i+1}">${i+1}</button>`).join("")}</div>
    <p class="small muted" style="margin-top:14px">${done} risposte date su ${n}. Le risposte restano salvate su questo dispositivo finché non consegni.</p></div>`;
    const box=$("ansBox");box.oninput=()=>{t.ans[t.cur]=box.value;saveDraft()};box.focus();
    const mv=i=>{t.ans[t.cur]=box.value;t.cur=i;showTest()};
    if($("qPrev"))$("qPrev").onclick=()=>mv(t.cur-1);
    if($("qNext"))$("qNext").onclick=()=>mv(t.cur+1);
    v.querySelectorAll("[data-q]").forEach(b=>b.onclick=()=>mv(+b.dataset.q));
    $("qExit").onclick=()=>{$("confirmBox").innerHTML=`<div class="confirm">Se esci il test viene annullato e le risposte si perdono. <div class="acts" style="margin-top:8px"><button class="btn sm red" id="xYes">Esci comunque</button><button class="btn sm" id="xNo">Continua il test</button></div></div>`;$("xYes").onclick=()=>{LS.del(draftKey());S.test=null;go("test")};$("xNo").onclick=()=>$("confirmBox").innerHTML=""};
    const end=()=>{t.ans[t.cur]=box.value;const empty=t.ans.filter(a=>!a.trim()).length;
      if(empty){$("confirmBox").innerHTML=`<div class="confirm">Hai ${empty} risposte vuote, che varranno 0. Vuoi consegnare comunque? <div class="acts" style="margin-top:8px"><button class="btn pri sm" id="cYes">Sì, consegna</button><button class="btn sm" id="cNo">Torna alle domande</button></div></div>`;$("cYes").onclick=consegna;$("cNo").onclick=()=>$("confirmBox").innerHTML=""}else consegna()};
    if($("qEnd"))$("qEnd").onclick=end;
  } else if(t.phase==="grading"){
    v.innerHTML=`<div class="q"><div class="panel" style="text-align:center;padding:40px"><h2><span class="spin"></span>Correzione in corso…</h2><p class="muted">Claude sta valutando le ${t.domande.length} risposte. Può richiedere un paio di minuti: non chiudere la pagina.</p></div></div>`;
  }
}
async function consegna(){
  const t=S.test;
  try{await post("test/"+t.id+"/consegna",{risposte:t.ans})}catch(e){$("confirmBox").innerHTML=`<div class="confirm">${esc(e.message)}</div>`;return}
  t.phase="grading";showTest();
  const poll=async()=>{
    if(S.test!==t)return;
    let r;try{r=await api("test/"+t.id)}catch(e){setTimeout(poll,4000);return}
    if(r.stato==="CORRETTO"){LS.del(draftKey());try{await loadMine()}catch(e){}showResultFrom(r)}
    else if(r.stato==="ERRORE"){t.phase="q";showTest();$("confirmBox").innerHTML=`<div class="confirm">La correzione non è riuscita: ${esc(r.errore||"errore")}. Le risposte sono ancora qui: riprova a consegnare.</div>`}
    else setTimeout(poll,3000);
  };
  setTimeout(poll,3000);
}
function showResultFrom(r){
  const det=JSON.parse(r.dettaglio||"[]");
  if(S.view!=="test"){go("test")}
  S.test={id:r.id,mid:r.materialeId,titolo:r.titolo,materia:r.materia,phase:"res",det,perc:r.percentuale,superato:r.superato};
  renderRetakes();showResult();window.scrollTo(0,0);
}
function showResult(){
  const t=S.test,v=$("v-test");
  v.innerHTML=`<div class="q"><div class="score ${t.superato?"pass":"fail"}"><div class="pc">${t.perc}%</div><div><h2 style="margin:0">${t.superato?"Test superato":"Ripetizione obbligatoria"}</h2>
  <p style="margin:6px 0 0">${t.superato?"Ottimo lavoro. Rileggi le correzioni qui sotto per fissare i punti deboli.":`Il punteggio è pari o inferiore al ${PASS}%: studia di nuovo le pagine guardando le risposte corrette, poi ripeti il test. Al prossimo tentativo avrai per quanto possibile domande diverse.`}</p>
  <div class="acts" style="margin-top:12px">${t.superato?'<button class="btn" id="rBack">Torna ai test</button>':`<button class="btn red" data-start="${t.mid}">Ripeti il test</button>`}</div></div></div>
  <h2>${esc(matOf(t.materia).n)} · ${esc(t.titolo)}: correzione e risposte giuste</h2>
  ${t.det.map((d,i)=>`<div class="res"><div class="hd"><b>${i+1}. ${esc(d.q)}</b><span class="v" style="color:${d.voto>=6?"var(--ok)":"var(--red)"}">${d.voto}/10</span></div>
  <div class="small muted" style="margin-top:6px">La tua risposta</div><div class="ans">${d.risposta?esc(d.risposta):'<i class="muted">nessuna risposta</i>'}</div>
  ${d.commento?`<div class="small"><b>Commento:</b> ${esc(d.commento)}</div>`:""}
  <div class="cor"><div class="small muted">Risposta corretta</div>${esc(d.a)}</div></div>`).join("")}
  ${t.superato?"":`<div class="alert"><div><b>Ripetizione obbligatoria.</b> Il test resta da ripetere finché non superi il ${PASS}%.</div><button class="btn red" data-start="${t.mid}">Ripeti il test</button></div>`}</div>`;
  if($("rBack"))$("rBack").onclick=()=>{S.test=null;go("test")};
}

/* ---------- back office: date ---------- */
function fillEvSelect(){
  const mat=$("mMat").value,cur=$("mEv").value;
  const evs=S.eventi.filter(e=>e.materia===mat&&daysTo(e.data)>=-7).sort((a,b)=>String(a.data).localeCompare(String(b.data)));
  $("mEv").innerHTML='<option value="">— nessuna —</option>'+evs.map(e=>`<option value="${e.id}">${esc(fmtShort(e.data)+" · "+(e.tipo==="verifica"?"Verifica":"Interrogazione")+(e.argomento?" · "+e.argomento:""))}</option>`).join("");
  if([...$("mEv").options].some(o=>o.value===cur))$("mEv").value=cur;
}
$("mMat").onchange=fillEvSelect;
function renderEvTable(){
  const ev=S.eventi.slice().sort((a,b)=>String(a.data).localeCompare(String(b.data)));
  $("evTable").innerHTML=ev.length?ev.map(e=>`<tr style="${daysTo(e.data)<0?"opacity:.55":""}"><td class="n">${esc(fmtShort(e.data))}</td><td><span class="tag" style="background:${matOf(e.materia).c};color:#fff">${esc(matOf(e.materia).n)}</span></td><td>${tagTipo(e.tipo)}</td><td>${esc(e.argomento||"")}${e.note?`<div class="small muted">${esc(e.note)}</div>`:""}</td><td style="white-space:nowrap"><button class="btn sm" data-edit="${e.id}">Modifica</button> <button class="btn sm red" data-del="${e.id}">Elimina</button></td></tr>`).join(""):`<tr><td colspan="5"><div class="empty">Nessuna data inserita. Usa il modulo qui sopra.</div></td></tr>`;
}
$("evTable").addEventListener("click",async e=>{
  const ed=e.target.closest("[data-edit]"),dl=e.target.closest("[data-del]");
  if(ed){const x=S.eventi.find(v=>v.id===+ed.dataset.edit);S.editEv=x.id;$("evData").value=String(x.data).slice(0,10);$("evMat").value=x.materia;document.querySelector(`input[name=evTipo][value=${x.tipo==="verifica"?"verifica":"interrogazione"}]`).checked=true;$("evArg").value=x.argomento||"";$("evNote").value=x.note||"";$("evFormTitle").textContent="Modifica data";$("evSave").textContent="Salva modifiche";$("evCancel").hidden=false;$("evForm").scrollIntoView({behavior:"smooth"})}
  if(dl){if(dl.dataset.sure){try{await post("eventi/"+dl.dataset.del+"/elimina");await loadEventi();render()}catch(err){sysNote(err.message)}}else{dl.dataset.sure="1";dl.textContent="Conferma?"}}
});
function resetEvForm(){S.editEv=null;$("evForm").reset();$("evFormTitle").textContent="Nuova data";$("evSave").textContent="Aggiungi data";$("evCancel").hidden=true}
$("evCancel").onclick=resetEvForm;
$("evForm").onsubmit=async e=>{e.preventDefault();
  const rec={data:$("evData").value,materia:$("evMat").value,tipo:document.querySelector("input[name=evTipo]:checked").value,argomento:$("evArg").value.trim(),note:$("evNote").value.trim()};
  try{if(S.editEv)await api("eventi/"+S.editEv,{method:"PUT",body:rec});else await post("eventi",rec);
    const keepD=rec.data,keepM=rec.materia;resetEvForm();$("evData").value=keepD;$("evMat").value=keepM;await loadEventi();render()}catch(err){sysNote("Salvataggio non riuscito: "+err.message)}};
$("quickForm").onsubmit=async e=>{e.preventDefault();
  const lines=$("quickTxt").value.split("\n").map(l=>l.trim()).filter(Boolean),bad=[];let ok=0;
  const findMat=s=>{s=s.toLowerCase().trim();return MATERIE.find(m=>m.n.toLowerCase()===s||m.id===s||m.n.toLowerCase().startsWith(s)||s.startsWith(m.n.toLowerCase().split(" ")[0]))};
  for(const l of lines){const p=l.split(/[;\t]/).map(x=>x.trim());const dm=(p[0]||"").match(/^(\d{1,2})[\/.-](\d{1,2})[\/.-](\d{2,4})$/);const mt=findMat(p[1]||"");
    if(!dm||!mt){bad.push(l);continue}let y=+dm[3];if(y<100)y+=2000;
    const tipo=/interr|orale/i.test(p[2]||"")?"interrogazione":"verifica";
    try{await post("eventi",{data:y+"-"+pad(dm[2])+"-"+pad(dm[1]),materia:mt.id,tipo,argomento:p.slice(3).join("; "),note:""});ok++}catch(err){bad.push(l)}}
  $("quickMsg").textContent=`${ok} date aggiunte.`+(bad.length?` Righe non riconosciute: ${bad.join(" | ")}`:"");if(!bad.length)$("quickTxt").value="";
  await loadEventi();render()};

/* ---------- back office: pagine da studiare ---------- */
// audio (lezioni registrate): il file va al server a fette da 20 MB, che lui rimette insieme; ogni fetta si riprova fino a 3 volte
const AUDIO_EXT=/\.(m4a|mp4|aac|mp3|wav|ogg|oga|opus|webm|flac|caf|3gp|amr)$/i,FETTA=20*1024*1024;
function isAudio(f){return /^audio\//.test(f.type)||AUDIO_EXT.test(f.name)}
async function uploadAudio(mid,f,prog){
  const parti=Math.max(1,Math.ceil(f.size/FETTA));if(parti>30)throw new Error(f.name+" supera 600 MB: dividilo in più file.");
  const gruppo=(crypto.randomUUID?crypto.randomUUID():Date.now()+"-"+Math.random().toString(36).slice(2)).replace(/[^\w-]/g,"");
  for(let k=1;k<=parti;k++){
    const fd=new FormData();fd.append("gruppo",gruppo);fd.append("parte",k);fd.append("parti",parti);fd.append("nome",f.name);
    fd.append("file",f.slice((k-1)*FETTA,k*FETTA,f.type||"application/octet-stream"),f.name);
    for(let t=1;;t++){try{await api("materiali/"+mid+"/pagine",{method:"POST",body:fd});break}catch(e){if(t>=3)throw e;await new Promise(r=>setTimeout(r,2000*t))}}
    prog(Math.round(k*100/parti))}
}
// riepilogo di studio (scansioni trascritte + appunti delle lezioni) da leggere nella pagina: titoli "##"/"--- x ---", elenchi "- ", grassetto "**"
function riepilogoBox(m){return m.stato==="PRONTO"?`<details class="rie" data-rie="${m.id}"><summary>📖 Leggi il riepilogo di studio</summary><div class="rie-t" id="rie-${m.id}"><p class="muted">Carico…</p></div><div class="small"><a href="${BASE}api/materiali/${m.id}/documento">Scarica in Word</a></div></details>`:""}
function riepilogoHtml(t){
  const inl=x=>esc(x).replace(/\*\*(.+?)\*\*/g,"<b>$1</b>");let h="",ul=false;const chiudi=()=>{if(ul){h+="</ul>";ul=false}};
  for(const r of t.replace(/\r/g,"").split("\n")){const x=r.trim();if(!x){chiudi();continue}
    let mm;
    if((mm=x.match(/^---\s*(.+?)\s*---$/))){chiudi();h+=`<h3>${inl(mm[1])}</h3>`}
    else if((mm=x.match(/^#{1,6}\s*(.+)$/))){chiudi();h+=`<h4>${inl(mm[1])}</h4>`}
    else if((mm=x.match(/^[-*•]\s+(.+)$/))){if(!ul){h+="<ul>";ul=true}h+=`<li>${inl(mm[1])}</li>`}
    else{chiudi();h+=`<p>${inl(x)}</p>`}}
  chiudi();return h||'<p class="muted">Il riepilogo è vuoto.</p>'}
document.addEventListener("toggle",async e=>{const d=e.target.closest?.("[data-rie]");if(!d||!d.open||d.dataset.ok)return;
  try{const t=await fetch(BASE+"api/materiali/"+d.dataset.rie+"/testo").then(r=>r.ok?r.text():Promise.reject());$("rie-"+d.dataset.rie).innerHTML=riepilogoHtml(t);d.dataset.ok="1"}
  catch(err){$("rie-"+d.dataset.rie).innerHTML='<p class="muted">Non riesco a caricare il riepilogo: riprova.</p>'}},true);
function fmtDur(s){s=+s||0;if(!s)return"";const h=Math.floor(s/3600),m=Math.round((s%3600)/60);return h?`${h} h ${m} min`:`${m} min`}
function canvasBlob(c){return new Promise(r=>c.toBlob(r,"image/jpeg",.85))}
async function imgToBlob(file){const bmp=await createImageBitmap(file);const sc=Math.min(1,1800/Math.max(bmp.width,bmp.height));const c=document.createElement("canvas");c.width=Math.round(bmp.width*sc);c.height=Math.round(bmp.height*sc);c.getContext("2d").drawImage(bmp,0,0,c.width,c.height);return canvasBlob(c)}
$("matForm").onsubmit=async e=>{e.preventDefault();
  const st=s=>$("mStatus").textContent=s;const files=[...$("mFiles").files];if(!files.length)return;$("mSave").disabled=true;
  try{
    const big=files.find(f=>f.size>25*1024*1024&&/pdf$/i.test(f.type||f.name));if(big)throw new Error(big.name+" supera 25 MB: dividilo in più PDF.");
    const {id}=await post("materiali",{materia:$("mMat").value,titolo:$("mTit").value.trim(),eventoId:+$("mEv").value||null});
    for(let i=0;i<files.length;i++){const f=files[i];st(`Carico ${i+1} di ${files.length}: ${f.name}`);
      if(isAudio(f)){await uploadAudio(id,f,p=>st(`Carico ${i+1} di ${files.length}: ${f.name} (${p}%)`));continue}
      const fd=new FormData();
      if(f.type==="application/pdf"||/\.pdf$/i.test(f.name))fd.append("file",new File([f],f.name,{type:"application/pdf"}));
      else fd.append("file",await imgToBlob(f),f.name.replace(/\.\w+$/,"")+".jpg");
      await api("materiali/"+id+"/pagine",{method:"POST",body:fd})}
    st(`Caricati ${files.length} file. Ora premi "Prepara le domande" sulla scheda qui sotto.`);$("mTit").value="";$("mFiles").value="";
    await loadMateriali();render()}
  catch(err){st("Caricamento non riuscito: "+err.message)}
  $("mSave").disabled=false};
function renderMatList(){
  const evById=Object.fromEntries(S.eventi.map(e=>[e.id,e]));
  $("matList").innerHTML=S.materiali.length?S.materiali.map(m=>{const ev=evById[m.eventoId],pg=(m.pagine||"").split(",").filter(Boolean).map(x=>{const[i,t]=x.split(":");return{id:i,pdf:t==="application/pdf",audio:/^audio\//.test(t)}}).filter(p=>!p.audio),
      au=(m.audio||"").split(",").filter(Boolean).map(x=>{const[i,d,ok,...n]=x.split(":");return{id:i,dur:d,ok:ok==="1",nome:n.join(":")}});
    const stTag=m.stato==="PRONTO"?`<span class="tag ok">${m.nDomande} domande pronte</span>`:m.stato==="IN_PREPARAZIONE"?'<span class="tag int">In preparazione</span>':m.stato==="ERRORE"?'<span class="tag ko">Errore</span>':'<span class="tag todo">Domande da preparare</span>';
    return `<div class="mat" style="--c:${matOf(m.materia).c}"><div><b style="font-family:Outfit">${esc(matOf(m.materia).n)}</b> ${stTag}</div>
    <h3>${esc(m.titolo)}</h3><div class="small muted">${ev?esc("Collegato a: "+(ev.tipo==="verifica"?"verifica":"interrogazione")+" del "+fmtShort(ev.data)):"Nessuna data collegata"} · ${pg.length} file${au.length?` · ${au.length} audio`:""}</div>
    <div class="thumbs">${pg.map(p=>p.pdf?`<a href="${BASE}api/pagine/${encodeURIComponent(p.id)}" target="_blank" rel="noopener" class="pdf">PDF</a>`:`<a href="${BASE}api/pagine/${encodeURIComponent(p.id)}" target="_blank" rel="noopener"><img src="${BASE}api/pagine/${encodeURIComponent(p.id)}" alt="Pagina" loading="lazy"></a>`).join("")}</div>
    ${au.map(a=>`<div class="audio small"><a href="${BASE}api/pagine/${encodeURIComponent(a.id)}" target="_blank" rel="noopener">🎧 ${esc(a.nome||"Audio")}</a>${a.dur>0?` · ${fmtDur(a.dur)}`:""} · ${a.ok?"trascritto":"da trascrivere"} <button class="btn sm" data-pdel="${a.id}" ${m.stato==="IN_PREPARAZIONE"?"disabled":""}>Togli</button></div>`).join("")}
    ${riepilogoBox(m)}
    ${m.stato==="IN_PREPARAZIONE"?`<div class="status"><span class="spin"></span>${esc(m.avanzamento||"In corso…")}</div>`:""}
    ${m.errore?`<div class="small" style="color:var(--red)">${esc(m.errore)}</div>`:""}
    ${m.stato==="PRONTO"?`<details data-dom="${m.id}"><summary class="small">Vedi le domande</summary><ol class="small" id="dom-${m.id}"><li class="muted">Carico…</li></ol></details>`:""}
    <div class="acts"><button class="btn sm pri" data-prep="${m.id}" ${m.stato==="IN_PREPARAZIONE"?"disabled":""}>${m.stato==="PRONTO"?"Rigenera domande":"Prepara le domande"}</button>${m.stato==="IN_PREPARAZIONE"?`<button class="btn sm" data-mstop="${m.id}">Ferma</button>`:""}<button class="btn sm red" data-mdel="${m.id}" ${m.stato==="IN_PREPARAZIONE"?"disabled":""}>Elimina</button></div></div>`}).join(""):`<div class="empty">Nessuna pagina caricata. Carica le scansioni del libro o degli appunti: Claude le leggerà e preparerà 30 domande, da cui ogni test ne estrae ${NQ}.</div>`;
}
$("matList").addEventListener("toggle",async e=>{const d=e.target.closest?.("[data-dom]");if(!d||!d.open)return;try{const q=await api("materiali/"+d.dataset.dom+"/domande");$("dom-"+d.dataset.dom).innerHTML=q.map(x=>`<li><b>${esc(x.q)}</b><br><span class="muted">${esc(x.a)}</span></li>`).join("")}catch(err){}},true);
$("matList").addEventListener("click",async e=>{
  const p=e.target.closest("[data-prep]"),d=e.target.closest("[data-mdel]"),f=e.target.closest("[data-mstop]"),pd=e.target.closest("[data-pdel]");
  if(pd){if(!pd.dataset.sure){pd.dataset.sure="1";pd.textContent="Conferma";return}
    try{await post("pagine/"+pd.dataset.pdel+"/elimina");await loadMateriali();render()}catch(err){sysNote(err.message)}return}
  if(f){f.disabled=true;try{await post("materiali/"+f.dataset.mstop+"/ferma");setTimeout(async()=>{try{await loadMateriali()}catch(e){}render()},1500)}catch(err){sysNote(err.message);f.disabled=false}return}
  if(p){p.disabled=true;try{await post("materiali/"+p.dataset.prep+"/prepara");await loadMateriali();render();pollPrep()}catch(err){sysNote(err.message);p.disabled=false}}
  if(d){if(!d.dataset.sure){d.dataset.sure="1";d.textContent="Conferma eliminazione";return}
    try{await post("materiali/"+d.dataset.mdel+"/elimina");await loadMateriali();render()}catch(err){sysNote(err.message)}}
});

/* ---------- back office: risultati ---------- */
function renderRis(){
  const rows=S.tutti.filter(r=>r.stato==="CORRETTO");
  $("risTable").innerHTML=rows.length?rows.map(r=>`<tr><td>${esc(r.studente)}</td><td class="n">${esc(fmtTs(r.iniziatoIl))}</td><td>${esc(matOf(r.materia).n)}</td><td>${esc(r.titolo)}</td><td class="n">${r.percentuale}%</td><td>${r.superato?'<span class="tag ok">Superato</span>':'<span class="tag ko">Da ripetere</span>'} <button class="btn sm" data-vedi="${r.id}">Correzione</button></td></tr>`).join(""):`<tr><td colspan="6"><div class="empty">Nessun test ancora svolto.</div></td></tr>`;
}

function sysNote(msg){const n=$("sysNote");n.textContent=msg;n.hidden=false;clearTimeout(sysNote.t);sysNote.t=setTimeout(()=>n.hidden=true,12000)}

render();
loadAll().then(()=>{if(!S.claude)sysNote("Sul server non è ancora configurata la chiave di Claude: date e pagine si possono inserire, ma domande e correzioni partiranno solo dopo averla aggiunta.")});
}
