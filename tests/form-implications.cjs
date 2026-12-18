const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const {synchronizeImplications: sync} = require('../src/Sts2.SeedFinder.Web/wwwroot/implications.js');
const catalog = {
  neowCurses: [], neowPositives: [{slug:'lead_paperweight'},{slug:'arcane_scroll'}], neowCoinFlip: [],
  neowCardRelics: [{slug:'lead_paperweight',draws:6},{slug:'arcane_scroll',draws:1}],
  ancients: [{id:'Vakuu',relics:[{slug:'fiddle'}]}],
  actContent: [{act:1,maps:['Overgrowth','Underdocks'],
    bosses:[{slug:'boss_a',maps:['Overgrowth']}], events:[{slug:'event_b',maps:['Underdocks']}]},{act:3}]
};
const fresh = () => ({players:2,neow:[],ancients:[],neowPicks:[],neowPickSet:[],runItems:[],bosses:[],events:[],act1:'any',ascension:0});
const source=fs.readFileSync(require.resolve('../src/Sts2.SeedFinder.Web/wwwroot/app.js'),'utf8');
const pickFunction = source.slice(source.indexOf('function impliedPick('),source.indexOf('// An explicit edit to a Neow requirement'));
function implied(state,slot) {
  return vm.runInNewContext(pickFunction+'; impliedPick(slot)',{state,slot,neowCardRelic:slug=>catalog.neowCardRelics.find(relic=>relic.slug===slug)});
}
let s=fresh(); s.players=1;s.neow=[{relic:'lead_paperweight',require:'any'}];
sync(s,catalog);assert.equal(implied(s,0),'lead_paperweight');
s.players=2;assert.equal(implied(s,0),null);assert.match(sync(s,catalog).join(' '),/does not identify/);
s.neow[0].require='p2';assert.equal(implied(s,0),null);assert.equal(implied(s,1),'lead_paperweight');
s.neow[0].require='all';assert.equal(implied(s,0),'lead_paperweight');assert.equal(implied(s,1),'lead_paperweight');
s.neow.push({relic:'arcane_scroll',require:'all'});assert.equal(implied(s,0),null);assert.match(sync(s,catalog).join(' '),/several possible/);
s=fresh();s.neowPicks[1]='lead_paperweight';s.neowPickSet[1]=true;sync(s,catalog);
assert.deepEqual(s.neow.map(row=>[row.relic,row.require]),[['lead_paperweight','p2']]);
const saved=JSON.stringify(s);sync(s,catalog);assert.equal(JSON.stringify(s),saved);
s.neowPicks[1]='arcane_scroll';sync(s,catalog);assert.equal(s.neow.length,1);assert.equal(s.neow[0].relic,'arcane_scroll');
s.neowPicks[1]='';sync(s,catalog);assert.equal(s.neow.length,0);
s.neow=[{relic:'lead_paperweight',require:'p2',cards:[]}];s.neowPicks[1]='lead_paperweight';sync(s,catalog);assert.equal(s.neow.length,1);assert.equal(s.neow[0].impliedBy,undefined);
s.specializedOn=true;sync(s,catalog);assert.equal(s.neow.length,1,'Keep explicit criteria while custom controls disable them');
s=fresh();s.runItems=[{kind:'relic',item:'fiddle',slot:1},{kind:'relic',item:'lead_paperweight',slot:0}];sync(s,catalog);
assert.equal(s.ancients[0].ancient,'Vakuu');assert.equal(s.ancients[0].require,'p2');assert.equal(s.neow[0].require,'p1');assert.equal(implied(s,0),'lead_paperweight');
const loaded=JSON.parse(JSON.stringify(s));sync(loaded,catalog);assert.deepEqual(loaded,s);
s.runItems[0].slot=-1;sync(s,catalog);assert.equal(s.ancients[0].require,'any');
s.runItems=[];sync(s,catalog);assert.equal(s.neow.length,0);assert.equal(s.ancients.length,0);
s=fresh();s.bosses=[{act:1,boss:'boss_a'}];sync(s,catalog);assert.equal(s.act1,'Overgrowth');
s.bosses=[];sync(s,catalog);assert.equal(s.act1,'any');
s.events=[{act:1,event:'event_b'}];sync(s,catalog);assert.equal(s.act1,'Underdocks');
s.act1='Overgrowth';delete s.impliedAct1;sync(s,catalog);assert.equal(s.act1,'Overgrowth','Preserve explicit map');
s=fresh();s.ascension=4;s.bosses=[{act:3,boss:'a'},{act:3,boss:'b'}];sync(s,catalog);assert.equal(s.ascension,10);
sync(s,catalog);assert.equal(s.ascension,10);assert.equal(s.impliedAscension,4);
s.bosses.pop();sync(s,catalog);assert.equal(s.ascension,4);
console.log('PASS form implications: solo/any/all/player, ambiguity, reverse picks, changes/removal, explicit preservation, save/reload, Ancient sources, maps and A10');
